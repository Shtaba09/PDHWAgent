using System;
using System.Collections.Generic;

namespace HardwareAgent
{
    public sealed class CrcHistory
    {
        public double Value { get; set; }
        public DateTime ObservedUtc { get; set; }
        public DateTime? LastIncreaseUtc { get; set; }
    }
    public sealed class FanHistory
    {
        public DateTime ObservedUtc { get; set; }
        public bool WasZero { get; set; }
        public double StoppedSeconds { get; set; }
        public HealthState Latched { get; set; }
    }
    public sealed class MonitorHistory
    {
        public Dictionary<string, CrcHistory> Crc { get; set; } = new Dictionary<string, CrcHistory>();
        public Dictionary<string, FanHistory> Fans { get; set; } = new Dictionary<string, FanHistory>();
        public string FanResetToken { get; set; } = Guid.NewGuid().ToString("N");
        public string LastServerResetToken { get; set; } = "";
        public void ResetFans() { Fans.Clear(); FanResetToken = Guid.NewGuid().ToString("N"); }
    }
}