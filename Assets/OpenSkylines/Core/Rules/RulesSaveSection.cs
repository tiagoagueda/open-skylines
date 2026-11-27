using System.IO;
using OpenSkylines.Core.Saving;
using Unity.Collections;
using Unity.Entities;

namespace OpenSkylines.Core.Rules
{
    /// <summary>
    /// The game's rule state (<see cref="RulesState"/>): sandbox or scenario
    /// unlocks, the scenario's outcome, the features it locked and those
    /// unlocked since, the objectives met or failed, and the tax rates the
    /// municipality set. A singleton nothing refers to, so the section owns
    /// no entities: it writes the values and sets them on read. Lists are
    /// written in the order the commands added them, which is the same on
    /// every replay.
    /// </summary>
    [SaveSection]
    public sealed class RulesSaveSection : SaveSection
    {
        public override string Id => "rules.state";
        // 2: whether the player kept playing after the scenario ended (RulesState.PlayingOn).
        public override int Version => 2;
        public override int Order => 550;

        public override void Write(SaveWriter w)
        {
            BinaryWriter o = w.Out;
            EntityManager em = w.EntityManager;
            bool has = RulesStateAccess.TryGet(em, out Entity e);
            o.Write(has);
            if (!has)
            {
                return;
            }

            RulesState state = em.GetComponentData<RulesState>(e);
            o.Write((byte)state.Mode);
            o.Write((byte)state.Outcome);
            o.Write(state.PlayingOn);

            DynamicBuffer<LockedFeature> locked = em.GetBuffer<LockedFeature>(e, true);
            o.Write(locked.Length);
            foreach (LockedFeature f in locked) o.Write(f.Id.ToString());

            DynamicBuffer<UnlockedFeature> unlocked = em.GetBuffer<UnlockedFeature>(e, true);
            o.Write(unlocked.Length);
            foreach (UnlockedFeature f in unlocked)
            {
                o.Write(f.Id.ToString());
                o.Write(f.CalendarMs);
            }

            DynamicBuffer<ObjectiveResult> objectives = em.GetBuffer<ObjectiveResult>(e, true);
            o.Write(objectives.Length);
            foreach (ObjectiveResult r in objectives)
            {
                o.Write(r.Id.ToString());
                o.Write(r.CalendarMs);
                o.Write(r.Failed);
            }

            DynamicBuffer<TaxRateSetting> taxes = em.GetBuffer<TaxRateSetting>(e, true);
            o.Write(taxes.Length);
            foreach (TaxRateSetting t in taxes)
            {
                o.Write(t.TaxId.ToString());
                o.Write(t.RateBp);
            }
        }

        public override void Read(SaveReader r)
        {
            BinaryReader i = r.In;
            EntityManager em = r.EntityManager;
            if (!i.ReadBoolean())
            {
                Clear(em);
                return;
            }

            Entity e = RulesStateAccess.GetOrCreate(em);
            var state = new RulesState { Mode = (UnlockMode)i.ReadByte(), Outcome = (ScenarioOutcome)i.ReadByte() };
            // Version 1 never asked at the end: a won or lost game from then is asked once it opens.
            state.PlayingOn = r.Version >= 2 && i.ReadBoolean();
            em.SetComponentData(e, state);

            DynamicBuffer<LockedFeature> locked = em.GetBuffer<LockedFeature>(e);
            locked.Clear();
            int n = i.ReadInt32();
            for (int k = 0; k < n; k++) locked.Add(new LockedFeature { Id = new FixedString64Bytes(i.ReadString()) });

            DynamicBuffer<UnlockedFeature> unlocked = em.GetBuffer<UnlockedFeature>(e);
            unlocked.Clear();
            n = i.ReadInt32();
            for (int k = 0; k < n; k++) unlocked.Add(new UnlockedFeature { Id = new FixedString64Bytes(i.ReadString()), CalendarMs = i.ReadInt64() });

            DynamicBuffer<ObjectiveResult> objectives = em.GetBuffer<ObjectiveResult>(e);
            objectives.Clear();
            n = i.ReadInt32();
            for (int k = 0; k < n; k++)
            {
                objectives.Add(new ObjectiveResult { Id = new FixedString64Bytes(i.ReadString()), CalendarMs = i.ReadInt64(), Failed = i.ReadBoolean() });
            }

            DynamicBuffer<TaxRateSetting> taxes = em.GetBuffer<TaxRateSetting>(e);
            taxes.Clear();
            n = i.ReadInt32();
            for (int k = 0; k < n; k++) taxes.Add(new TaxRateSetting { TaxId = new FixedString64Bytes(i.ReadString()), RateBp = i.ReadInt32() });
        }

        /// <summary>A save from before rule state was saved: unlocks, objectives and tax rates start afresh, as they did then.</summary>
        public override void ReadMissing(SaveReader r) => Clear(r.EntityManager);

        /// <summary>No rule state: everything unlocked, no tax set (what a world with no singleton means).</summary>
        static void Clear(EntityManager em)
        {
            if (RulesStateAccess.TryGet(em, out Entity e))
            {
                em.DestroyEntity(e);
            }
        }
    }
}
