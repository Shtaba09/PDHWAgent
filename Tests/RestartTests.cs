using System;
using HardwareAgent;
internal static class RestartTests
{
 internal static void Run(Action<bool,string> check)
 {
  var plan=new DailyRestartSchedule();
  check(!plan.Due(TimeSpan.FromHours(23.99),false),"daily restart is not early");
  check(plan.Due(TimeSpan.FromHours(24),false),"restart due at 24h uptime");
  check(!plan.Due(TimeSpan.FromHours(25),true),"settings/update/shutdown defers daily restart");
  plan.Failed(TimeSpan.FromHours(24));
  check(!plan.Due(TimeSpan.FromHours(24)+TimeSpan.FromMinutes(4),false),"failed helper launch does not retry each UI tick");
  check(plan.Due(TimeSpan.FromHours(24)+TimeSpan.FromMinutes(5),false),"failed launch retries after five minutes");
  check(!new DailyRestartSchedule().Due(TimeSpan.Zero,false),"replacement process starts a new daily interval");
 }
}