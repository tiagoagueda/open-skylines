using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Air
{
    /// <summary>What a piece of an airport is (<see cref="AirportPiece"/>).</summary>
    public enum AirportPieceKind : byte
    {
        RunwaySection,
        RunwayThreshold,
        Taxiway,
        Stand,
        Terminal,
        JetBridge,
        ControlTower,
        FireStation,
        Hangar,
        Windsock,
    }

    /// <summary>
    /// One model of an airport where it stands: map metres, and the heading
    /// its model's +Z faces (degrees clockwise from north, as
    /// <c>AssetModels.YawOf</c>). Runway pieces stand on the runway's grade
    /// (<see cref="OnRunway"/>); the rest on the ground.
    /// </summary>
    public readonly struct AirportPiece
    {
        public readonly AirportPieceKind Kind;

        /// <summary>The model, as &lt;package id&gt;/&lt;asset id&gt;.</summary>
        public readonly string AssetId;

        public readonly float X, Z;
        public readonly float YawDeg;

        /// <summary>Metres from the runway's middle towards end B, and towards the terminal's side.</summary>
        public readonly float Along, Across;

        public AirportPiece(AirportPieceKind kind, string assetId, float x, float z, float yawDeg, float along, float across)
        {
            Kind = kind;
            AssetId = assetId;
            X = x;
            Z = z;
            YawDeg = AirportRunway.NormaliseDegrees(yawDeg);
            Along = along;
            Across = across;
        }

        public bool OnRunway => Kind == AirportPieceKind.RunwaySection || Kind == AirportPieceKind.RunwayThreshold;
    }

    /// <summary>
    /// An aircraft stand (<see cref="AirportLayout.Stands"/>): where an
    /// airliner parks, nose in towards the terminal. Map metres.
    /// </summary>
    public readonly struct AirportStand
    {
        /// <summary>From 0, along the apron from end A's side.</summary>
        public readonly int Index;

        /// <summary>The middle of the stand.</summary>
        public readonly float X, Z;

        /// <summary>The heading a parked airliner faces (towards the terminal), degrees.</summary>
        public readonly float NoseDeg;

        /// <summary>Where its nose stops: the stop bar.</summary>
        public readonly float StopX, StopZ;

        /// <summary>Where it joins the parallel taxiway: the end of its lead-in line.</summary>
        public readonly float EntryX, EntryZ;

        /// <summary>A contact stand at the terminal (a jet bridge where the terminal has them); otherwise remote.</summary>
        public readonly bool Contact;

        public AirportStand(int index, float x, float z, float noseDeg, float stopX, float stopZ, float entryX, float entryZ, bool contact)
        {
            Index = index;
            X = x;
            Z = z;
            NoseDeg = noseDeg;
            StopX = stopX;
            StopZ = stopZ;
            EntryX = entryX;
            EntryZ = entryZ;
            Contact = contact;
        }
    }

    /// <summary>
    /// A rectangle on the map in a runway's frame: <see cref="AirportRunway"/>'s
    /// direction is its length. Map metres.
    /// </summary>
    public readonly struct AirportArea
    {
        public readonly float CentreX, CentreZ;

        /// <summary>Unit direction of its length (the runway's heading).</summary>
        public readonly float ForwardX, ForwardZ;

        /// <summary>Half its size across and along the runway.</summary>
        public readonly float HalfWidth, HalfLength;

        public AirportArea(float centreX, float centreZ, float forwardX, float forwardZ, float halfWidth, float halfLength)
        {
            CentreX = centreX;
            CentreZ = centreZ;
            float n = (float)Math.Sqrt(forwardX * forwardX + forwardZ * forwardZ);
            ForwardX = n > 0f ? forwardX / n : 0f;
            ForwardZ = n > 0f ? forwardZ / n : 1f;
            HalfWidth = Math.Max(0f, halfWidth);
            HalfLength = Math.Max(0f, halfLength);
        }

        public float RightX => ForwardZ;
        public float RightZ => -ForwardX;

        public bool Contains(float x, float z, float margin = 0f)
        {
            float dx = x - CentreX, dz = z - CentreZ;
            return Math.Abs(dx * RightX + dz * RightZ) <= HalfWidth + margin && Math.Abs(dx * ForwardX + dz * ForwardZ) <= HalfLength + margin;
        }

        /// <summary>Its corners, in order round it.</summary>
        public (float x, float z)[] Corners()
        {
            var c = new (float, float)[4];
            int i = 0;
            foreach ((float sa, float sr) in new[] { (-1f, -1f), (-1f, 1f), (1f, 1f), (1f, -1f) })
            {
                c[i++] = (CentreX + ForwardX * HalfLength * sa + RightX * HalfWidth * sr, CentreZ + ForwardZ * HalfLength * sa + RightZ * HalfWidth * sr);
            }

            return c;
        }

        /// <summary>Whether two areas overlap (separating axes).</summary>
        public bool Overlaps(in AirportArea o)
        {
            return !Separated(this, o, ForwardX, ForwardZ) && !Separated(this, o, RightX, RightZ) &&
                   !Separated(this, o, o.ForwardX, o.ForwardZ) && !Separated(this, o, o.RightX, o.RightZ);
        }

        static bool Separated(in AirportArea a, in AirportArea b, float ax, float az)
        {
            float ra = Math.Abs(a.RightX * ax + a.RightZ * az) * a.HalfWidth + Math.Abs(a.ForwardX * ax + a.ForwardZ * az) * a.HalfLength;
            float rb = Math.Abs(b.RightX * ax + b.RightZ * az) * b.HalfWidth + Math.Abs(b.ForwardX * ax + b.ForwardZ * az) * b.HalfLength;
            return Math.Abs((b.CentreX - a.CentreX) * ax + (b.CentreZ - a.CentreZ) * az) >= ra + rb;
        }
    }

    /// <summary>
    /// Where everything of an airport stands (issue #219): the runway in
    /// whole pieces with a threshold at each end, the parallel taxiway on the
    /// terminal's side and a link taxiway to it at each end, the stands in a
    /// row along the far side of the taxiway, the terminal behind them (its
    /// airside facing the runway, its forecourt away from it) with its jet
    /// bridges, the control tower and the fire station at either end of the
    /// apron, a hangar for the large airport and a windsock across from the
    /// touchdown zone. All follows from the airport's type, runway and side,
    /// so none of it is saved. The frame: "along" metres from the runway's
    /// middle towards end B; "across" metres from its centre line towards the
    /// terminal.
    ///
    /// The models of core.europe-airports run their ground pieces along their
    /// X; a terminal's, a stand's and the buildings' fronts face +Z. A model
    /// turned to yaw h has its +X towards h + 90°. The game mirrors glTF X
    /// (docs/ASSETS.md), so the threshold's bar, at the model's -X in glTF,
    /// is at its +X in the game: it faces out of the runway's end.
    /// </summary>
    public sealed class AirportLayout
    {
        /// <summary>The runway and taxiway models' lengths, and a stand's size (across, deep), metres.</summary>
        public const float RunwayPieceM = 60f, TaxiwayPieceM = 50f, StandWidthM = 45f, StandDepthM = 50f;

        /// <summary>Half the width of the runway's and the taxiway's models with their shoulders, metres.</summary>
        public const float RunwayHalfM = 30f, TaxiwayHalfM = 19f;

        /// <summary>Clear ground kept beyond each runway end (the runway end safety area's start), metres.</summary>
        public const float EndClearM = 60f;

        /// <summary>From a stand's middle to its stop bar, towards the terminal, metres (the stand model).</summary>
        public const float StopBarM = 17f;

        /// <summary>
        /// From the large terminal's model origin to a jet bridge's, towards
        /// the runway, metres: the bridgeheads stand 35.55 m out, the bridge's
        /// link meets them 13.05 m behind its origin (both models recentred).
        /// </summary>
        public const float JetBridgeSetbackM = 48.6f;

        readonly List<AirportPiece> m_Pieces = new List<AirportPiece>();
        readonly List<AirportStand> m_Stands = new List<AirportStand>();

        public AirportType Type { get; }
        public AirportRunway Runway { get; }

        /// <summary>+1: the terminal side is to the right of the runway's heading (looking from end A to B); -1: to the left.</summary>
        public int Side { get; }

        /// <summary>Every model, runway first, in a fixed order.</summary>
        public IReadOnlyList<AirportPiece> Pieces => m_Pieces;

        /// <summary>The stands, in order along the apron.</summary>
        public IReadOnlyList<AirportStand> Stands => m_Stands;

        /// <summary>Across from the runway's centre line: the parallel taxiway's centre line, the stands' middles and the terminal's model origin.</summary>
        public float TaxiwayAcross { get; }
        public float StandsAcross { get; }
        public float TerminalAcross { get; }

        /// <summary>Along the runway: the link taxiways from each end to the parallel taxiway (end A's, end B's).</summary>
        public float LinkAlongA => -Runway.LengthM * 0.5f + RunwayPieceM * 0.5f;
        public float LinkAlongB => Runway.LengthM * 0.5f - RunwayPieceM * 0.5f;

        /// <summary>The heading of the across direction (towards the terminal), degrees.</summary>
        public float AcrossDeg => AirportRunway.NormaliseDegrees(Runway.HeadingDeg + 90f * Side);

        /// <summary>The terminal's model origin and the middle of its forecourt (its landside edge, where the road comes), map metres.</summary>
        public (float x, float z) Terminal => Point(0f, TerminalAcross);
        public (float x, float z) Forecourt => Point(0f, TerminalAcross + Type.TerminalDepthM * 0.5f);

        /// <summary>The ground the airport takes: the runway with its strip and clear ends, the taxiway, apron, terminal and the rest.</summary>
        public AirportArea Area { get; }

        public AirportLayout(AirportType type, in AirportRunway runway, int side)
        {
            Type = type ?? throw new ArgumentNullException(nameof(type));
            Runway = runway;
            Side = side < 0 ? -1 : 1;
            TaxiwayAcross = type.TaxiwaySeparationM;
            StandsAcross = TaxiwayAcross + TaxiwayHalfM + StandDepthM * 0.5f;
            TerminalAcross = StandsAcross + type.TerminalSetbackM;
            Build();

            float near = -type.StripHalfWidthM;
            float far = TerminalAcross + type.TerminalDepthM * 0.5f;
            (float cx, float cz) = Point(0f, (near + far) * 0.5f);
            Area = new AirportArea(cx, cz, runway.DirX, runway.DirZ, (far - near) * 0.5f, runway.LengthM * 0.5f + EndClearM);
        }

        /// <summary>A point of the airport's frame on the map.</summary>
        public (float x, float z) Point(float along, float across)
        {
            Runway.ToWorld(along, across * Side, out float x, out float z);
            return (x, z);
        }

        /// <summary>A map point in the airport's frame (the inverse of <see cref="Point"/>).</summary>
        public (float along, float across) Local(float x, float z)
        {
            Runway.ToLocal(x, z, out float along, out float right);
            return (along, right * Side);
        }

        void Add(AirportPieceKind kind, string asset, float along, float across, float yaw)
        {
            (float x, float z) = Point(along, across);
            m_Pieces.Add(new AirportPiece(kind, asset, x, z, yaw, along, across));
        }

        void Build()
        {
            const string pack = Airports.AirportsPack + "/";
            float h = Runway.HeadingDeg;
            float alongYaw = h - 90f;                 // a ground piece's X along the runway
            float acrossYaw = AcrossDeg - 90f;        // a ground piece's X across it
            float facingRunway = AcrossDeg + 180f;    // a building's front (+Z) towards the runway
            float half = Runway.LengthM * 0.5f;

            // The runway: whole pieces, a threshold at each end with its bar facing out.
            int n = Math.Max(2, (int)Math.Round(Runway.LengthM / RunwayPieceM));
            for (int i = 0; i < n; i++)
            {
                float along = -half + RunwayPieceM * (i + 0.5f);
                if (i == 0) Add(AirportPieceKind.RunwayThreshold, pack + "runway-threshold", along, 0f, h + 90f);
                else if (i == n - 1) Add(AirportPieceKind.RunwayThreshold, pack + "runway-threshold", along, 0f, h - 90f);
                else Add(AirportPieceKind.RunwaySection, pack + "runway-section", along, 0f, alongYaw);
            }

            // The parallel taxiway, centred on the runway's middle, the full length.
            int m = Math.Max(1, (int)Math.Ceiling(Runway.LengthM / TaxiwayPieceM - 0.001));
            for (int i = 0; i < m; i++)
            {
                Add(AirportPieceKind.Taxiway, pack + "taxiway-section", -m * TaxiwayPieceM * 0.5f + TaxiwayPieceM * (i + 0.5f), TaxiwayAcross, alongYaw);
            }

            // A link taxiway at each end, from the runway's shoulder to the parallel taxiway's.
            float linkFrom = RunwayHalfM, linkTo = TaxiwayAcross - TaxiwayHalfM;
            int links = Math.Max(1, (int)Math.Round((linkTo - linkFrom) / TaxiwayPieceM));
            foreach (float along in new[] { LinkAlongA, LinkAlongB })
            {
                for (int i = 0; i < links; i++)
                {
                    Add(AirportPieceKind.Taxiway, pack + "taxiway-section", along, linkTo - TaxiwayPieceM * (i + 0.5f), acrossYaw);
                }
            }

            // The stands: the contact stands at the terminal's gates, then the remote ones beyond it, one either side in turn.
            var standsAlong = new List<(float along, bool contact)>();
            for (int i = 0; i < Type.ContactStands; i++)
            {
                standsAlong.Add(((i - (Type.ContactStands - 1) * 0.5f) * Type.ContactSpacingM, true));
            }

            float contactHalf = Type.ContactStands > 0 ? (Type.ContactStands - 1) * 0.5f * Type.ContactSpacingM + StandWidthM * 0.5f : 0f;
            float remoteFirst = Math.Max(contactHalf, Type.TerminalWidthM * 0.5f) + StandWidthM * 0.5f;
            for (int k = 0; k < Type.RemoteStands; k++)
            {
                float d = remoteFirst + StandWidthM * (k / 2);
                standsAlong.Add((k % 2 == 0 ? d : -d, false));
            }

            standsAlong.Sort((a, b) => a.along.CompareTo(b.along));
            float apronHalf = StandWidthM * 0.5f;
            for (int i = 0; i < standsAlong.Count; i++)
            {
                (float along, bool contact) = standsAlong[i];
                apronHalf = Math.Max(apronHalf, Math.Abs(along) + StandWidthM * 0.5f);
                Add(AirportPieceKind.Stand, pack + "aircraft-stand", along, StandsAcross, facingRunway);
                (float x, float z) = Point(along, StandsAcross);
                (float sx, float sz) = Point(along, StandsAcross + StopBarM);
                (float ex, float ez) = Point(along, TaxiwayAcross);
                m_Stands.Add(new AirportStand(i, x, z, AcrossDeg, sx, sz, ex, ez, contact));
            }

            // The terminal, its jet bridges at the contact stands (the bridge's link on the terminal's bridgehead, its cab at the parked airliner's door).
            Add(AirportPieceKind.Terminal, Type.TerminalAsset, 0f, TerminalAcross, facingRunway);
            if (Type.JetBridges)
            {
                float bridgeAcross = TerminalAcross - JetBridgeSetbackM;
                foreach ((float along, bool contact) in standsAlong)
                {
                    if (contact) Add(AirportPieceKind.JetBridge, pack + "jet-bridge", along, bridgeAcross, facingRunway);
                }
            }

            // The tower and the fire station at the ends of the apron, the hangar beyond the tower, the windsock across from end A's touchdown zone.
            Add(AirportPieceKind.ControlTower, pack + "control-tower", apronHalf + 60f, StandsAcross + 10f, facingRunway);
            Add(AirportPieceKind.FireStation, pack + "airport-fire-station", -(apronHalf + 60f), StandsAcross, facingRunway);
            if (Type.Hangar)
            {
                Add(AirportPieceKind.Hangar, pack + "hangar", apronHalf + 200f, TaxiwayAcross + TaxiwayHalfM + 32f, facingRunway);
            }

            Add(AirportPieceKind.Windsock, pack + "windsock", -half + 300f, -(Type.StripHalfWidthM - 15f), 0f);
        }

        /// <summary>
        /// The way an airliner taxis from a stand to line up on a runway end
        /// (0: end A, for a take-off towards B; 1: end B): back out of the
        /// stand to the parallel taxiway, along it to that end's link
        /// taxiway, across onto the runway's centre line at its threshold.
        /// Map metres, corners only; reversed, the way in after landing at
        /// the other end. Empty for a stand it does not have.
        /// </summary>
        public List<(float x, float z)> TaxiRoute(int stand, int end)
        {
            var route = new List<(float x, float z)>();
            if (stand < 0 || stand >= m_Stands.Count) return route;
            AirportStand s = m_Stands[stand];
            (float along, float _) = Local(s.X, s.Z);
            float link = end == 0 ? LinkAlongA : LinkAlongB;
            route.Add((s.StopX, s.StopZ));
            route.Add(Point(along, TaxiwayAcross));
            route.Add(Point(link, TaxiwayAcross));
            route.Add(Point(link, 0f));
            return route;
        }
    }
}
