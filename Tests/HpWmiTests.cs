using System;
using System.Collections.Generic;
using System.Linq;
using HardwareAgent;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;

internal static class HpWmiTests
{
    private static Dictionary<string, object> Row(string instance, string name, double value)
    {
        return new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase) {
            {"InstanceName", instance}, {"Name", name}, {"CurrentReading", value},
            {"SensorType", (ushort)12}, {"BaseUnits", (ushort)19}, {"RateUnits", (ushort)0},
            {"UnitModifier", 0}, {"OperationalStatus", (ushort)2}, {"CurrentState", "Normal"}, {"Active", true}
        };
    }
    internal static void Run(Action<bool, string> check)
    {
        var now = DateTime.UtcNow;
        var cpuRow = Row(@"ACPI\PNP0C14\3_0", "CPU Fan Speed", 973);
        var cpu = HpWmiFanParser.Parse(cpuRow, now);
        var rear = HpWmiFanParser.Parse(Row(@"ACPI\PNP0C14\3_2", "Rear Chassis Fan Speed", 785), now);
        var psu = HpWmiFanParser.Parse(Row(@"ACPI\PNP0C14\3_3", "Power Supply Fan Speed", 798), now);
        check(cpu.Metrics[0].Value == 973 && rear.Metrics[0].Value == 785 && psu.Metrics[0].Value == 798, "Reported HP CPU / rear / PSU RPM are parsed exactly");
        check(cpu.Fan.CpuCooling && !rear.Fan.CpuCooling && !psu.Fan.CpuCooling, "CPU cooling role suggested only for the named CPU fan");
        var aliasRow = Row(@"acpi\pnp0c14\3_0", "CPU Fan Speed", 972);
        var alias = HpWmiFanParser.Parse(aliasRow, now.AddSeconds(1));
        var merged = ComponentDeduplicator.Merge(new[] { cpu, rear, psu, alias });
        check(merged.Count == 3 && merged.Find(c => c.Id == cpu.Id).Metrics[0].Value == 972, "HP class aliases share stable identity and newest RPM");
        var frontRow = Row(@"ACPI\PNP0C14\3_1", "Front Chassis Fan Speed", 0);
        frontRow["CurrentState"] = "Not Present"; frontRow["OperationalStatus"] = (ushort)12;
        var front = HpWmiFanParser.Parse(frontRow, now);
        check(!front.Metrics[0].Value.HasValue && front.Metrics[0].UnavailableReason.Contains("Not Present"), "Uninstalled HP fan with raw zero is unavailable, not stopped");
        var evaluator = new HealthEvaluator(new Dictionary<string,double>());
        evaluator.Evaluate(front, new ServerPolicy(), now);
        check(front.Metrics[0].State == HealthState.NoData, "Not Present HP fan cannot generate a zero RPM alert");
        cpuRow["CurrentReading"] = 0;
        var stopped = HpWmiFanParser.Parse(cpuRow, now); evaluator.Evaluate(stopped, new ServerPolicy(), now);
        check(stopped.Metrics[0].State == HealthState.Attention, "Present HP CPU fan at zero RPM generates Attention");
        cpuRow["CurrentState"] = "Stalled"; cpuRow["OperationalStatus"] = (ushort)6;
        check(HpWmiFanParser.Parse(cpuRow, now).Metrics[0].Value == 0, "Explicit HP Stalled state preserves measured zero RPM");
        var scaled = Row("scale", "Fan", 97.3); scaled["UnitModifier"] = 1;
        check(Math.Abs(HpWmiFanParser.Parse(scaled, now).Metrics[0].Value.Value - 973) < .0001, "HP decimal UnitModifier scales the native reading");
        scaled["CurrentReading"] = -1;
        check(!HpWmiFanParser.Parse(scaled, now).Metrics[0].Value.HasValue, "Negative HP RPM is unavailable");
        scaled["CurrentReading"] = double.NaN;
        check(!HpWmiFanParser.Parse(scaled, now).Metrics[0].Value.HasValue, "NaN HP RPM is unavailable");
        scaled["CurrentReading"] = 1000; scaled["UnitModifier"] = 0.5;
        check(!HpWmiFanParser.Parse(scaled, now).Metrics[0].Value.HasValue, "Fractional HP unit exponent is rejected");
        scaled["UnitModifier"] = 0; scaled["Active"] = false;
        check(!HpWmiFanParser.Parse(scaled, now).Metrics[0].Value.HasValue, "Inactive HP sensor is not a live RPM source");
        scaled["Active"] = true; scaled["OperationalStatus"] = 0;
        check(!HpWmiFanParser.Parse(scaled, now).Metrics[0].Value.HasValue, "Unknown operational state does not invent valid RPM");
        scaled["OperationalStatus"] = 2; scaled["BaseUnits"] = 1;
        check(HpWmiFanParser.Parse(scaled, now) == null, "Percent values cannot masquerade as measured RPM");
        scaled["BaseUnits"] = 19; scaled["SensorType"] = 2;
        check(HpWmiFanParser.Parse(scaled, now) == null, "HP temperatures are not duplicated as fans");
        scaled["SensorType"] = 12; scaled["RateUnits"] = 3;
        check(!HpWmiFanParser.Parse(scaled, now).Metrics[0].Value.HasValue, "Unsupported HP rate unit is unavailable");
        var noId = Row("", "", 1000);
        check(HpWmiFanParser.Parse(noId, now) == null, "Nameless HP sensor without identity is skipped");
        string wire = JsonConvert.SerializeObject(new[] {cpu, rear, psu, front}, new JsonSerializerSettings { ContractResolver = new CamelCasePropertyNamesContractResolver() });
        check(wire.Contains("\"fan_rpm\"") && wire.Contains("\"kind\":\"board\"") && !wire.Contains("NaN"), "HP fans retain the existing server 1.2.0 telemetry contract");
    }
}