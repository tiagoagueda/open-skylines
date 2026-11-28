using OpenSkylines.Core.Districts;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Transport;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Adds a named district (with no land yet: paint it with
    /// <see cref="PaintDistrictCommand"/>). It gets the lowest free number,
    /// so replays agree.
    /// </summary>
    public sealed class CreateDistrictCommand : ISimCommand
    {
        public readonly string Name;

        /// <summary>0xRRGGBB, or null for the next colour of the palette.</summary>
        public readonly uint? Colour;

        public DistrictEdit Result { get; private set; } = DistrictEdit.Unknown;

        /// <summary>The new district's number, 0 when refused.</summary>
        public byte Created { get; private set; }

        public CreateDistrictCommand(string name, uint? colour = null)
        {
            Name = name;
            Colour = colour;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (!MapSession.HasMap) return;
            Result = MapSession.Current.Districts.Create(Name, Colour, out byte id);
            Created = id;
        }
    }

    /// <summary>Renames a district.</summary>
    public sealed class RenameDistrictCommand : ISimCommand
    {
        public readonly byte District;
        public readonly string Name;

        public DistrictEdit Result { get; private set; } = DistrictEdit.Unknown;

        public RenameDistrictCommand(byte district, string name)
        {
            District = district;
            Name = name;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (!MapSession.HasMap) return;
            Result = MapSession.Current.Districts.Rename(District, Name);
        }
    }

    /// <summary>Changes a district's colour on the map.</summary>
    public sealed class SetDistrictColourCommand : ISimCommand
    {
        public readonly byte District;

        /// <summary>0xRRGGBB.</summary>
        public readonly uint Colour;

        public DistrictEdit Result { get; private set; } = DistrictEdit.Unknown;

        public SetDistrictColourCommand(byte district, uint colour)
        {
            District = district;
            Colour = colour;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (!MapSession.HasMap) return;
            TerrainMap map = MapSession.Current;
            Result = map.Districts.SetColour(District, Colour);
            if (Result == DistrictEdit.Ok) map.DistrictCells.Touch();
        }
    }

    /// <summary>
    /// A district's delivery window (issue #182): lorries load and unload in it only between
    /// these hours of the day (past midnight when the end is earlier); vans at any time. Off
    /// takes the window away. On with no hours takes the ruleset's (<see cref="DeliveryWindows.Default"/>).
    /// </summary>
    public sealed class SetDistrictDeliveryWindowCommand : ISimCommand
    {
        public readonly byte District;
        public readonly bool On;

        /// <summary>Minutes of the day it opens and closes; negative for the ruleset's.</summary>
        public readonly int FromMinute;
        public readonly int ToMinute;

        public DistrictEdit Result { get; private set; } = DistrictEdit.Unknown;

        public SetDistrictDeliveryWindowCommand(byte district, bool on, int fromMinute = -1, int toMinute = -1)
        {
            District = district;
            On = on;
            FromMinute = fromMinute;
            ToMinute = toMinute;
        }

        /// <summary>The window it sets: none when off, the ruleset's when no hours are given.</summary>
        public DeliveryWindow Window =>
            !On ? DeliveryWindow.AnyTime
            : FromMinute < 0 || ToMinute < 0 ? DeliveryWindows.Default
            : new DeliveryWindow(FromMinute, ToMinute);

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (!MapSession.HasMap) return;
            Result = MapSession.Current.Districts.SetLorryWindow(District, Window);
        }
    }

    /// <summary>Deletes a district: its land is then in no district. Buildings and people stay.</summary>
    public sealed class DeleteDistrictCommand : ISimCommand
    {
        public readonly byte District;

        public DistrictEdit Result { get; private set; } = DistrictEdit.Unknown;

        /// <summary>Cells the district covered.</summary>
        public int CellsCleared { get; private set; }

        public DeleteDistrictCommand(byte district) => District = district;

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (!MapSession.HasMap) return;
            TerrainMap map = MapSession.Current;
            if (!map.Districts.Contains(District))
            {
                Result = DistrictEdit.Unknown;
                return;
            }

            // Its policies go with it (issue #318): its number may be given to a new district.
            PolicyMechanisms.ForgetDistrict(entityManager, tick, District);
            CellsCleared = DistrictLayer.Clear(map.DistrictCells, District);
            Result = map.Districts.Remove(District);
        }
    }

    /// <summary>
    /// Paints a district within a radius, or (district 0) takes the land out
    /// of every district. Painting moves land from whatever district it was in.
    /// </summary>
    public sealed class PaintDistrictCommand : ISimCommand, IValidatedCommand
    {
        /// <summary>The limits its constructor keeps to, checked again for a peer's copy, which none made (issue #500).</summary>
        public string Validate() => CommandLimits.Range("Radius", Radius, 1f, PaintZoneCommand.MaxRadius);

        public readonly float2 Centre;
        public readonly float Radius;

        /// <summary>The district's number, or <see cref="DistrictSet.None"/> to erase.</summary>
        public readonly byte District;

        /// <summary>Cells changed when applied; -1 when no district has that number.</summary>
        public int CellsChanged { get; private set; }

        public PaintDistrictCommand(float2 centre, float radius, byte district)
        {
            Centre = centre;
            Radius = math.clamp(radius, 1f, PaintZoneCommand.MaxRadius);
            District = district;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (!MapSession.HasMap) return;
            CellsChanged = DistrictLayer.Paint(MapSession.Current, Centre, Radius, District);
        }
    }
}
