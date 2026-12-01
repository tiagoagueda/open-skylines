using System.Collections.Generic;
using OpenSkylines.Core.Saving;
using Unity.Entities;

namespace OpenSkylines.Simulation.Roads
{
    /// <summary>
    /// Which road and railway segments are a placed landmark's decks (issue
    /// #591, <see cref="LandmarkDeck"/>): each segment, the placed asset that
    /// owns it, which of its decks it is and the advisory speed across it. The
    /// segments themselves are saved with the roads, before this. A save from
    /// before has none (its landmarks carried nothing).
    /// </summary>
    [SaveSection]
    public sealed class LandmarkDeckSaveSection : SaveSection
    {
        public override string Id => "roads.landmark-decks";
        /// <summary>Version 3 adds the deck stopping rule. Version 2 added pipe and cable bridges (<see cref="LandmarkUtilityRun"/>); a version 1 save has none.</summary>
        public override int Version => 3;

        /// <summary>After the roads, whose segments it refers to.</summary>
        public override int Order => 107;

        public override void Write(SaveWriter w)
        {
            List<Entity> decks = w.Owned(ComponentType.ReadOnly<LandmarkDeck>());
            w.Out.Write(decks.Count);
            foreach (Entity deck in decks)
            {
                LandmarkDeck d = w.EntityManager.GetComponentData<LandmarkDeck>(deck);
                w.WriteEntity(deck);
                w.Out.Write(d.AssetId);
                w.Out.Write(d.Deck);
                w.Out.Write(d.AdvisorySpeed);
                w.Out.Write((byte)d.Stopping);
            }

            // Version 2: the utility lines that are a landmark's pipe or cable bridge (saved with the utilities).
            List<Entity> runs = w.Owned(ComponentType.ReadOnly<LandmarkUtilityRun>());
            w.Out.Write(runs.Count);
            foreach (Entity run in runs)
            {
                LandmarkUtilityRun u = w.EntityManager.GetComponentData<LandmarkUtilityRun>(run);
                w.WriteEntity(run);
                w.Out.Write(u.AssetId);
                w.Out.Write(u.Deck);
            }
        }

        public override void Read(SaveReader r)
        {
            int count = r.In.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                Entity deck = r.ReadEntity();
                var d = new LandmarkDeck { AssetId = r.In.ReadInt32(), Deck = r.In.ReadByte(), AdvisorySpeed = r.In.ReadSingle() };
                if (r.Version >= 3) d.Stopping = (OpenSkylines.Core.Transport.BusStoppingRule)r.In.ReadByte();
                if (deck != Entity.Null && r.EntityManager.Exists(deck) && !r.EntityManager.HasComponent<LandmarkDeck>(deck))
                {
                    r.EntityManager.AddComponentData(deck, d);
                }
            }

            if (r.Version < 2)
            {
                return;
            }

            int runs = r.In.ReadInt32();
            for (int i = 0; i < runs; i++)
            {
                Entity run = r.ReadEntity();
                var u = new LandmarkUtilityRun { AssetId = r.In.ReadInt32(), Deck = r.In.ReadByte() };
                if (run != Entity.Null && r.EntityManager.Exists(run) && !r.EntityManager.HasComponent<LandmarkUtilityRun>(run))
                {
                    r.EntityManager.AddComponentData(run, u);
                }
            }
        }
    }
}
