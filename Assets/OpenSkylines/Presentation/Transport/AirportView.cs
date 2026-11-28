using System.Collections.Generic;
using OpenSkylines.Core.Air;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Presentation.Assets;
using OpenSkylines.Simulation.Transport;
using Unity.Entities;
using UnityEngine;

namespace OpenSkylines.Presentation.Transport
{
    /// <summary>
    /// Draws the airports (issue #219) with the models of core.europe-airports
    /// where their layout puts them (<see cref="AirportLayout.Pieces"/>): the
    /// runway pieces on the runway's grade, everything else on the ground.
    /// The world matrices are rebuilt only when the airports change. Reads the
    /// simulation only.
    /// </summary>
    public sealed class AirportView : MonoBehaviour
    {
        readonly List<(uint key, Matrix4x4 world)> m_Drawn = new List<(uint, Matrix4x4)>();
        readonly Dictionary<string, uint> m_Keys = new Dictionary<string, uint>();
        uint m_Revision = uint.MaxValue;
        AirportBook m_Book;
        AssetCatalog m_Catalog;

        void LateUpdate()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            AirportBook book = AirportSystem.Of(world)?.Book;
            if (book == null)
            {
                return;
            }

            if (book != m_Book || book.Revision != m_Revision || AssetCatalog.Current != m_Catalog)
            {
                Rebuild(book);
            }

            foreach ((uint key, Matrix4x4 m) in m_Drawn)
            {
                AssetModels.Draw(key, m);
            }
        }

        void Rebuild(AirportBook book)
        {
            m_Book = book;
            m_Revision = book.Revision;
            m_Catalog = AssetCatalog.Current;
            m_Keys.Clear();
            m_Drawn.Clear();
            foreach (Airport a in book.All)
            {
                AirportLayout layout = a.Layout;
                if (layout == null) continue;
                foreach (AirportPiece p in layout.Pieces)
                {
                    if (!m_Keys.TryGetValue(p.AssetId, out uint key))
                    {
                        key = m_Catalog?.Find(p.AssetId)?.Key ?? 0;
                        m_Keys[p.AssetId] = key;
                    }

                    if (key == 0) continue;
                    float y = p.OnRunway ? a.Runway.HeightAt(p.Along) : MapSession.HasMap ? MapSession.GroundHeight(p.X, p.Z) : a.Runway.Elevation;
                    m_Drawn.Add((key, Matrix4x4.TRS(new Vector3(p.X, y, p.Z), Quaternion.Euler(0f, p.YawDeg, 0f), Vector3.one)));
                }
            }
        }
    }
}
