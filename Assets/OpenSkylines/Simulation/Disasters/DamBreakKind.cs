using System.Collections.Generic;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Simulation.Utilities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Disasters
{
    /// <summary>
    /// A dam break as a disaster (<see cref="DisasterIds.DamBreak"/>), on the
    /// dams' own safety model (issue #401, <see cref="DamSafetySession.Break"/>):
    /// set off by hand it breaks the dam at its place (or the nearest within
    /// its reach); every other break (overtopping, age, an earthquake, the
    /// <c>damsafety</c> console) is recorded as one, so warnings, response
    /// and damage hear of all of them. Never drawn by the scheduler: the dams'
    /// model decides when a dam fails. Its notices are the dams'.
    /// </summary>
    public sealed class DamBreakKind : DisasterKind
    {
        public override string Id => DisasterIds.DamBreak;
        public override string Name => Translations.Mark("Dam break");
        public override DisasterHazard Hazards => DisasterHazard.Water;
        public override IReadOnlyList<string> Needs => new[] { DisasterFeatures.Dam };
        public override bool PostsOwnNotices => true;

        /// <summary>The people in deep or fast flood water are drawn from the households (issue #580, <c>FloodPeopleSystem</c>).</summary>
        public override bool CountsOwnCasualties => true;
        public override long ImpactMs(double severity) => 6 * DisasterTime.Hour;
        public override long AftermathMs(double severity) => 5 * DisasterTime.Day;
        public override float RadiusM(double severity) => (float)(1_000 + 9_000 * severity);

        /// <summary>The flood wave's depth, metres, that counts as the worst (severity 1).</summary>
        public const float WorstDepthM = 15f;

        static bool s_Breaking, s_Recording;

        /// <summary>Breaks the dam: its place's target, else the nearest finished dam within its reach.</summary>
        public override void OnImpact(Disaster d, DisasterContext ctx)
        {
            if (s_Recording || (d.Data is bool recorded && recorded))
            {
                d.Data = true;   // the dams' model broke it already
                return;
            }

            Dam dam = DamSession.Current?.Get(d.Place.TargetId);
            if (dam == null || !dam.Built)
            {
                dam = DamSession.At(new float2(d.Place.X, d.Place.Z), d.RadiusM);
                if (dam == null || !dam.Built) return;
                d.Place.TargetId = dam.Id;
            }

            s_Breaking = true;
            try
            {
                DamBreakWave wave = DamSafetySession.Break(dam.Id, DamFailureCause.Triggered, ctx.NowMs);
                if (wave != null && wave.Warned) ctx.Scheduler.Warn(d, ctx.NowMs);
            }
            finally
            {
                s_Breaking = false;
            }
        }

        /// <summary>
        /// Records a break the dams' model made (from <see cref="DamSafetySession"/>'s
        /// events) as a disaster striking now, warned when the dam had its
        /// warning plan. Not for breaks this kind made itself.
        /// </summary>
        public static Disaster Record(int damId, DamBreakWave wave, long nowMs)
        {
            if (s_Breaking || wave == null) return null;
            DisasterScheduler s = DisasterSession.Scheduler;
            if (s == null) return null;
            float depth = wave.Stations.Count > 0 ? wave.Stations[0].DepthM : 0f;
            double severity = math.saturate(depth / WorstDepthM);
            var place = new DisasterPlace(wave.X, wave.Z, math.max(1_000f, wave.LengthM), damId);
            DisasterOrigin origin = wave.Cause == DamFailureCause.Triggered ? DisasterOrigin.ByHand : DisasterOrigin.Natural;
            Disaster d;
            s_Recording = true;
            try
            {
                d = s.Start(DisasterIds.DamBreak, severity, place, origin, nowMs, out _);
            }
            finally
            {
                s_Recording = false;
            }

            if (d == null) return null;
            d.Data = true;
            if (wave.Warned) s.Warn(d, nowMs);
            return d;
        }

        public override void WriteData(Disaster d, System.IO.BinaryWriter w) => w.Write(d.Data is bool b && b);

        public override void ReadData(Disaster d, System.IO.BinaryReader r, int length) => d.Data = r.ReadBoolean();
    }
}
