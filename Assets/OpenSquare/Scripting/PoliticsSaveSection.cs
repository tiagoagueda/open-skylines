using System.IO;
using OpenSquare.Core.Politics;
using OpenSquare.Core.Saving;

namespace OpenSquare.Scripting
{
    /// <summary>
    /// Politics in saved games: parties, seats, the coalition, proposals,
    /// promises, elections, the news and households' opinions
    /// (<see cref="PoliticsWorld.Write"/>). Politics lives outside ECS, so the
    /// section owns no entities. A load keeps the bytes until the game's
    /// first tick, when <see cref="PoliticsSystem"/> rebuilds politics under
    /// the loaded ruleset.
    /// </summary>
    [SaveSection]
    public sealed class PoliticsSaveSection : SaveSection
    {
        public override string Id => "politics";

        static PoliticsSaveSection()
        {
            // Version 2 added the open proposals' payloads at the very end
            // (PoliticsWorld.WritePayloads): a version 1 save has none.
            SaveMigrations.RegisterSection("politics", 1, bytes =>
            {
                if (bytes.Length == 0 || bytes[0] == 0)
                {
                    return bytes;
                }

                var upgraded = new byte[bytes.Length + sizeof(int)];
                System.Array.Copy(bytes, upgraded, bytes.Length);
                return upgraded; // the payload count, 0
            });

            // Version 3 added the outages politics watches (issue #316,
            // PoliticsWorld.WriteOutages) after the payloads: a version 2 save has none.
            SaveMigrations.RegisterSection("politics", 2, bytes =>
            {
                if (bytes.Length == 0 || bytes[0] == 0)
                {
                    return bytes;
                }

                var upgraded = new byte[bytes.Length + sizeof(int)];
                System.Array.Copy(bytes, upgraded, bytes.Length);
                return upgraded; // the outage count, 0
            });

            // Version 4 (issue #314) ends with whether the households' opinions are of the
            // electorate read now: a version 3 save's were the stand-in's, so false (dropped on load).
            SaveMigrations.RegisterSection("politics", 3, bytes =>
            {
                if (bytes.Length == 0 || bytes[0] == 0)
                {
                    return bytes;
                }

                var upgraded = new byte[bytes.Length + sizeof(bool)];
                System.Array.Copy(bytes, upgraded, bytes.Length);
                return upgraded; // false
            });

            // Version 5 (issue #325) ends with the state's budget and the requests made to
            // the state (PoliticsWorld.WriteLobbying): a version 4 save has none, all zeros.
            SaveMigrations.RegisterSection("politics", 4, bytes =>
            {
                if (bytes.Length == 0 || bytes[0] == 0)
                {
                    return bytes;
                }

                // Year, this year's money, granted this year, granted in all, the next id, the count.
                var upgraded = new byte[bytes.Length + sizeof(int) + 3 * sizeof(long) + 2 * sizeof(int)];
                System.Array.Copy(bytes, upgraded, bytes.Length);
                return upgraded;
            });

            // The bytes are read as the newest layout (PoliticsSession.Start), so every
            // version needs its step. Versions 6 (issue #560), 7 (issue #579), 8
            // (issues #755 and #763) and 9 (#829) each added counted lists at the very
            // end: an older save has them empty, zero counts (one, one, two and one).
            SaveMigrations.RegisterSection("politics", 5, bytes => AppendEmptyCounts(bytes, 1));
            SaveMigrations.RegisterSection("politics", 6, bytes => AppendEmptyCounts(bytes, 1));
            SaveMigrations.RegisterSection("politics", 7, bytes => AppendEmptyCounts(bytes, 2));
            // Version 9 (#829) adds what moved a referendum's voters, one counted list.
            SaveMigrations.RegisterSection("politics", 8, bytes => AppendEmptyCounts(bytes, 1));
            // Version 10 (#829) adds the state's works under way, one counted list.
            SaveMigrations.RegisterSection("politics", 9, bytes => AppendEmptyCounts(bytes, 1));
        }

        static byte[] AppendEmptyCounts(byte[] bytes, int counts)
        {
            if (bytes.Length == 0 || bytes[0] == 0)
            {
                return bytes;
            }

            var upgraded = new byte[bytes.Length + counts * sizeof(int)];
            System.Array.Copy(bytes, upgraded, bytes.Length);
            return upgraded;
        }

        // The section's layout is the model's; bump both together.
        public override int Version => PoliticsWorld.SaveVersion;

        public override int Order => 500;

        public override void Write(SaveWriter w)
        {
            BinaryWriter o = w.Out;
            PoliticsWorld world = PoliticsSession.Current;
            if (world != null)
            {
                o.Write(true);
                world.Write(o);
            }
            else if (PoliticsSession.PendingLoad != null)
            {
                // Loaded but not yet rebuilt (saved before the first tick): the same bytes again.
                o.Write(true);
                o.Write(PoliticsSession.PendingLoad);
            }
            else
            {
                // No ruleset in force, or saved before politics began: it starts fresh on load.
                o.Write(false);
            }
        }

        public override void Read(SaveReader r)
        {
            BinaryReader i = r.In;
            PoliticsSession.PendingLoad = null;
            if (!i.ReadBoolean())
            {
                return;
            }

            using var copy = new MemoryStream();
            i.BaseStream.CopyTo(copy);
            PoliticsSession.PendingLoad = copy.ToArray();
        }

        public override void ReadMissing(SaveReader r) => PoliticsSession.PendingLoad = null;
    }
}
