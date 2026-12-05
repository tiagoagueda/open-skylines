using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSquare.Core.Assets;
using OpenSquare.Core.Rail;
using OpenSquare.Core.Sky;
using OpenSquare.Core.Transit;
using OpenSquare.Core.Transport;

namespace OpenSquare.Tests
{
    /// <summary>
    /// Maglev and vacuum-tube lines (#420), rack railways (#427), ski lifts
    /// and runs (#426) and depots per system (#433): their kinds, rules,
    /// content and the depots their lines run from.
    /// </summary>
    public class SpecialTransitTests
    {
        static byte Lane(RailKind kind) => (byte)(kind + 1);

        static TransitVehicleType Train(TransitMode mode, EnergySource energy = EnergySource.OverheadWire, int gauge = RailRules.StandardGaugeMm) =>
            new TransitVehicleType { Id = "test." + mode, Mode = mode, Energy = energy, GaugeMm = gauge };

        [TearDown]
        public void TearDown() => RailRules.Current = null;

        // ------------------------------------------------------------ kinds and rules

        [Test]
        public void TheNewKindsHaveTheirWordsInRulesetsAndTheLineTool()
        {
            Assert.That(RailKind.Rack.Key(), Is.EqualTo("rack"));
            Assert.That(RailKind.Maglev.Key(), Is.EqualTo("maglev"));
            Assert.That(RailKind.VacuumTube.Key(), Is.EqualTo("vacuum_tube"));
            Assert.That(RailKindExtensions.TryParse("hyperloop", out RailKind tube) && tube == RailKind.VacuumTube, Is.True);
            Assert.That(RailKindExtensions.TryParse("cog", out RailKind rack) && rack == RailKind.Rack, Is.True);
            Assert.That(LineKinds.TryParse("maglev", out TransitMode m) && m == TransitMode.Maglev, Is.True);
            Assert.That(LineKinds.TryParse("vacuum-tube", out TransitMode v) && v == TransitMode.VacuumTube, Is.True);
            Assert.That(LineKinds.TryParse("rack", out TransitMode r) && r == TransitMode.RackRailway, Is.True);
            Assert.That(LineKinds.TryParse("tube", out _), Is.False, "the Tube is London's metro, not a vacuum tube");
            foreach (TransitMode mode in new[] { TransitMode.RackRailway, TransitMode.Maglev, TransitMode.VacuumTube })
            {
                Assert.That(LineKinds.All, Has.Member(mode));
                Assert.That(TrainRoutes.KindOf(mode), Is.Not.Null, mode.ToString());
                Assert.That(VehicleSpec.LineKindWords, Has.Member(TrainRoutes.KindOf(mode).Value.Key()), "a vehicle can name it");
            }

            Assert.That(TransitModes.RulesetPart(TransitMode.Maglev), Is.EqualTo(("rail", "maglev")));
            Assert.That(TransitModes.RulesetPart(TransitMode.HeavyRail), Is.EqualTo(("rail", "heavy")));
            Assert.That(LineKinds.DefaultTimetable(TransitMode.Maglev).Kind, Is.EqualTo(TimetableKind.ClockFace));
        }

        [Test]
        public void RackTrackClimbsSteepGradesSlowly()
        {
            RailRules rules = RailRules.Default();
            RailKindRules rack = rules.Kind(RailKind.Rack);
            Assert.That(rack.MaxGrade, Is.EqualTo(0.25f), "Abt, Strub and Riggenbach rack");
            Assert.That(rack.MaxGrade, Is.GreaterThan(rules.Kind(RailKind.LightRail).MaxGrade * 4));
            Assert.That(rack.DesignSpeed * 3.6f, Is.EqualTo(30f).Within(0.1f));
            Assert.That(rack.GaugeMm, Is.EqualTo(RailRules.MetreGaugeMm));
            Assert.That(RailPresets.Allowed(RailKind.Rack, Electrification.ThirdRail, rules), Is.False, "no conductor rail beside the rack");
            Assert.That(RailPresets.BuiltIn(rules).Where(s => s.Kind == RailKind.Rack).Max(s => s.TrackCount), Is.EqualTo(2));
            Assert.That(RailPresets.BuiltIn(rules).Any(s => s.Kind == RailKind.Rack && s.GaugeMm == RailRules.StandardGaugeMm), Is.True);
        }

        [Test]
        public void RackTrainsRunOnAdhesionTrackBetweenRackSectionsButNoOtherTrainClimbsTheRack()
        {
            RailRules.Current = RailRules.Default();
            Assert.That(TrainRoutes.KindRunsOn(RailKind.Rack, RailKind.Rack), Is.True);
            Assert.That(TrainRoutes.KindRunsOn(RailKind.Rack, RailKind.LightRail), Is.True, "a mixed adhesion and rack line");
            Assert.That(TrainRoutes.KindRunsOn(RailKind.Rack, RailKind.Commuter), Is.True);
            Assert.That(TrainRoutes.KindRunsOn(RailKind.Rack, RailKind.HighSpeed), Is.False);
            Assert.That(TrainRoutes.KindRunsOn(RailKind.Commuter, RailKind.Rack), Is.False, "no cogwheel");
            Assert.That(TrainRoutes.KindRunsOn(RailKind.LightRail, RailKind.Rack), Is.False);

            TransitVehicleType railcar = Train(TransitMode.RackRailway, gauge: RailRules.MetreGaugeMm);
            Assert.That(TrainRoutes.CanRun(railcar, RailRules.MetreGaugeMm, Lane(RailKind.Rack), RailRules.MetreGaugeMm, true, false, false), Is.True);
            Assert.That(TrainRoutes.CanRun(railcar, RailRules.MetreGaugeMm, Lane(RailKind.Commuter), RailRules.MetreGaugeMm, true, false, false), Is.True);
            Assert.That(TrainRoutes.CanRun(railcar, RailRules.MetreGaugeMm, Lane(RailKind.Rack), RailRules.MetreGaugeMm, false, false, false), Is.False, "an electric railcar needs its wire");
            Assert.That(TrainRoutes.CanRun(railcar, RailRules.MetreGaugeMm, Lane(RailKind.Commuter), RailRules.StandardGaugeMm, true, false, false), Is.False, "metre gauge");
        }

        [Test]
        public void MaglevAndTubeGuidewaysTakeOnlyTheirOwnTrainsAndPowerThem()
        {
            RailRules.Current = RailRules.Default();
            foreach (RailKind kind in new[] { RailKind.Maglev, RailKind.VacuumTube })
            {
                foreach (RailKind other in new[] { RailKind.LightRail, RailKind.Metro, RailKind.Commuter, RailKind.Heavy, RailKind.HighSpeed, RailKind.Rack })
                {
                    Assert.That(TrainRoutes.KindRunsOn(other, kind), Is.False, $"{other} on {kind}");
                    Assert.That(TrainRoutes.KindRunsOn(kind, other), Is.False, $"{kind} on {other}");
                }
            }

            TransitVehicleType maglev = Train(TransitMode.Maglev), pod = Train(TransitMode.VacuumTube);
            Assert.That(TrainRoutes.CanRun(maglev, maglev.GaugeMm, Lane(RailKind.Maglev), RailRules.StandardGaugeMm, false, false, false), Is.True, "no wire: the guideway drives it");
            Assert.That(TrainRoutes.CanRun(pod, pod.GaugeMm, Lane(RailKind.VacuumTube), RailRules.StandardGaugeMm, false, false, false), Is.True);
            Assert.That(TrainRoutes.CanRun(maglev, maglev.GaugeMm, Lane(RailKind.VacuumTube), RailRules.StandardGaugeMm, false, false, false), Is.False);
            Assert.That(TrainRoutes.CanRun(maglev, maglev.GaugeMm, Lane(RailKind.HighSpeed), RailRules.StandardGaugeMm, true, false, false), Is.False);
            Assert.That(TrainRoutes.CanRun(Train(TransitMode.HighSpeedRail), RailRules.StandardGaugeMm, Lane(RailKind.Maglev), RailRules.StandardGaugeMm, true, false, false), Is.False);
        }

        [Test]
        public void FutureRailIsBuiltForItsSpeedUnwiredAndNeverOnTheLevel()
        {
            RailRules rules = RailRules.Default();
            RailRules.Current = rules;
            Assert.That(rules.MinCurveRadius(RailKind.Maglev, 500f / 3.6f), Is.InRange(6000f, 7500f), "a Transrapid needs about 6.6 km at 500 km/h");
            Assert.That(rules.MinCurveRadius(RailKind.VacuumTube, 1000f / 3.6f), Is.GreaterThan(20_000f));
            Assert.That(rules.MinCurveRadius(RailKind.VacuumTube, 1000f / 3.6f), Is.GreaterThan(rules.MinCurveRadius(RailKind.HighSpeed, 300f / 3.6f) * 4));
            Assert.That(rules.OwnerOf(RailKind.Maglev), Is.EqualTo(TransportOwner.State));

            List<RailCrossSection> maglev = RailPresets.BuiltIn(rules).Where(s => s.Kind == RailKind.Maglev).ToList();
            Assert.That(maglev.Select(s => s.TrackCount).Distinct().OrderBy(n => n), Is.EqualTo(new[] { 1, 2 }));
            Assert.That(maglev.All(s => s.Electrification == Electrification.None && s.GaugeMm == RailRules.StandardGaugeMm && !s.IsDualGauge), Is.True,
                "one preset per track count: the guideway powers its trains");
            Assert.That(maglev.All(s => s.Validate(rules).Count == 0), Is.True);
            Assert.That(maglev[0].SpeedLimit * 3.6f, Is.EqualTo(500f).Within(0.5f));
            Assert.That(maglev.All(s => !s.AllowsLevelCrossings), Is.True);
            Assert.That(RailPresets.BuiltIn(rules).First(s => s.Kind == RailKind.VacuumTube).AllowsLevelCrossings, Is.False);
            Assert.That(RailPresets.BuiltIn(rules).First(s => s.Kind == RailKind.Rack && s.Electrification == Electrification.None).AllowsLevelCrossings, Is.True);
            Assert.That(RailPresets.BuiltIn(rules).First(s => s.Kind == RailKind.Metro && s.Electrification == Electrification.None).AllowsLevelCrossings, Is.False, "as before");
            Assert.That(RailPresets.BuiltIn(rules).First(s => s.Kind == RailKind.Commuter && s.Electrification == Electrification.Overhead).AllowsLevelCrossings, Is.True, "as before");

            // The names the track menu shows.
            Assert.That(RailPresets.NameParts(RailKind.Maglev, 2, Electrification.None).kind, Is.EqualTo("Maglev guideway"));
            Assert.That(RailPresets.NameParts(RailKind.VacuumTube, 1, Electrification.None).kind, Is.EqualTo("Vacuum tube"));
        }

        [Test]
        public void ATrainWithNoGaugeOfItsOwnIsBuiltToTheTracks()
        {
            var commuter = (byte)(RailKind.Commuter + 1);
            TransitVehicleType generic = TransitVehicleCatalog.ChoicesFor(TransitMode.CommuterRail).FirstOrDefault(t => t.GaugeMm == 0);
            Assume.That(generic, Is.Not.Null, "a commuter train on the rules' gauge");
            Assert.That(TrainRoutes.CanRun(generic, TrainRoutes.GaugeOf(generic, RailRules.Current), commuter, RailRules.IberianGaugeMm, true, false, false), Is.False);

            TransitVehicleType iberian = TransitVehicleCatalog.AtGauge(generic, RailRules.IberianGaugeMm);
            Assert.That(iberian, Is.Not.Null, "commuter track is laid to Iberian gauge too, so its trains are built to it (issue #619)");
            Assert.That(iberian.Id, Is.EqualTo(generic.Id + "@" + RailRules.IberianGaugeMm));
            Assert.That(TransitVehicleCatalog.Type(iberian.Id), Is.SameAs(iberian), "a line keeps the id and finds the same train");
            Assert.That(TrainRoutes.CanRun(iberian, TrainRoutes.GaugeOf(iberian, RailRules.Current), commuter, RailRules.IberianGaugeMm, true, false, false), Is.True);
            Assert.That(TrainRoutes.CanRun(iberian, TrainRoutes.GaugeOf(iberian, RailRules.Current), commuter, RailRules.StandardGaugeMm, true, false, false), Is.False);
            Assert.That(TransitVehicleCatalog.AtEveryGauge(generic), Does.Contain(iberian));
            Assert.That(TransitVehicleCatalog.AtGauge(generic, TrainRoutes.GaugeOf(generic, RailRules.Current)), Is.SameAs(generic));

            TransitVehicleType ownGauge = TransitVehicleCatalog.Type("highspeed.8car");
            Assert.That(TransitVehicleCatalog.AtGauge(ownGauge, RailRules.IberianGaugeMm), Is.Null, "a train with its own gauge is not rebuilt");
            Assert.That(TransitVehicleCatalog.Type("highspeed.8car@1668"), Is.Null);
            Assert.That(TransitVehicleCatalog.AtGauge(TransitVehicleCatalog.DefaultFor(TransitMode.Bus), RailRules.IberianGaugeMm), Is.Null);
        }

        [Test]
        public void CopiedRulesKeepWhatTheKindsAre()
        {
            RailRules copy = RailRules.Default().Clone();
            Assert.That(copy.Kind(RailKind.Maglev).PoweredGuideway, Is.True);
            Assert.That(copy.Kind(RailKind.Maglev).Electrifications, Is.EqualTo(new[] { Electrification.None }));
            Assert.That(copy.AlsoRunsOn(RailKind.Rack, RailKind.LightRail), Is.True);
            Assert.That(copy.LevelCrossings(RailKind.HighSpeed), Is.False);
        }

        // ------------------------------------------------------------ vehicles as content

        [Test]
        public void TheVehiclePacksOfferRackMaglevAndTubeTrainsFromTheirDates()
        {
            var vehicles = new Dictionary<string, (string kind, int year)>
            {
                ["core.vehicles-switzerland/ch-rack-railcar"] = ("rack", 1989),
                ["core.vehicles-china/cn-maglev"] = ("maglev", 2004),
                ["core.vehicles-japan/jp-maglev"] = ("maglev", 2034),
                ["core.vehicles-future/fu-vacuum-tube-pod"] = ("vacuum_tube", 2045),
            };
            foreach ((string fullId, (string kind, int year)) in vehicles)
            {
                string[] parts = fullId.Split('/');
                string path = System.IO.Path.Combine(TransportContent.BasePackageFolder(), "..", parts[0], "assets", parts[1], "asset.toml");
                Assert.That(System.IO.File.Exists(path), Is.True, path);
                string text = System.IO.File.ReadAllText(path);
                Assert.That(text, Does.Contain($"line_kind = \"{kind}\""), fullId);
                Assert.That(text, Does.Contain($"available = \"{year}\""), fullId);
            }
        }

        [Test]
        public void ARackLocomotivePushesItsCoachesAndKeepsToTheRack()
        {
            RailRules.Current = RailRules.Default();
            string folder = System.IO.Path.Combine(TransportContent.BasePackageFolder(), "..", "core.vehicles-switzerland");
            var errors = new List<string>();
            Dictionary<string, AssetDefinition> swiss;
            using (Core.Modding.ModPackage package = Core.Modding.ModPackage.Open(folder))
            {
                swiss = AssetDefinition.ReadAll(package, errors).ToDictionary(a => a.Id);
            }

            Assert.That(errors, Is.Empty, string.Join("\n", errors));
            AssetDefinition loco = swiss["ch-rack-loco"], coach = swiss["ch-rack-coach"];
            Assert.That(loco.Spec.RackOnly && loco.Spec.PushesUphill, Is.True);
            Assert.That(coach.Spec.RackOnly || coach.Spec.PushesUphill, Is.False, "the coaches have no drive");
            Assert.That(TransitVehicleCatalog.ModeOf(loco), Is.EqualTo(TransitMode.RackRailway), "a rack line runs it instead of railcars");

            TransitVehicleType train = TransitVehicleCatalog.FromTrain("ch-rack-loco", loco.Name, TransitMode.RackRailway,
                "core.vehicles-switzerland/ch-rack-loco", loco, "core.vehicles-switzerland/ch-rack-coach", coach);
            Assert.That(train.Cars, Is.EqualTo(3));
            Assert.That(train.EndCars, Is.EqualTo(1), "one locomotive, two coaches");
            Assert.That(train.Capacity, Is.EqualTo(coach.Spec.Passengers * 2));
            Assert.That(train.RackOnly && train.PushesUphill, Is.True);
            Assert.That(train.MaxGradientPermille, Is.EqualTo(250));
            // The rack's speed: no faster than the Abt rack lets it (the lanes' limit there), and slower on Locher's.
            Assert.That(train.MaxSpeedKmh / 3.6f, Is.LessThanOrEqualTo(RailRules.Current.RackSystem("abt").RackSpeed));

            // Rack-only: on the rack, never on the adhesion track a railcar also takes.
            int gauge = TrainRoutes.GaugeOf(train, RailRules.Current);
            Assert.That(gauge, Is.EqualTo(RailRules.MetreGaugeMm));
            Assert.That(TrainRoutes.CanRun(train, gauge, Lane(RailKind.Rack), RailRules.MetreGaugeMm, false, false, false), Is.True, "a diesel needs no wire");
            Assert.That(TrainRoutes.CanRun(train, gauge, Lane(RailKind.Commuter), RailRules.MetreGaugeMm, false, false, false), Is.False, "no adhesion drive");
            Assert.That(TrainRoutes.CanRun(train, gauge, Lane(RailKind.LightRail), RailRules.MetreGaugeMm, false, false, false), Is.False);
            TransitVehicleType railcar = Train(TransitMode.RackRailway, EnergySource.Diesel, RailRules.MetreGaugeMm);
            Assert.That(TrainRoutes.CanRun(railcar, RailRules.MetreGaugeMm, Lane(RailKind.Commuter), RailRules.MetreGaugeMm, false, false, false), Is.True);
        }

        [Test]
        public void APushingLocomotiveStaysAtTheDownhillEnd()
        {
            // Climbing (the front higher than the back): the locomotive pushes from behind.
            Assert.That(RackTrains.LocoAtFront(true, frontHeight: 120f, backHeight: 110f, wasAtFront: true), Is.False);
            // Coming down: it leads.
            Assert.That(RackTrains.LocoAtFront(true, 110f, 120f, wasAtFront: false), Is.True);
            // On the level (a station) it keeps its end, whichever it was.
            Assert.That(RackTrains.LocoAtFront(true, 100f, 100f + RackTrains.LevelRise * 0.5f, wasAtFront: false), Is.False);
            Assert.That(RackTrains.LocoAtFront(true, 100f, 100f, wasAtFront: true), Is.True);
            // A locomotive that hauls leads, uphill too.
            Assert.That(RackTrains.LocoAtFront(false, 120f, 110f, wasAtFront: false), Is.True);
        }

        // ------------------------------------------------------------ running tracks apart (#433)

        [Test]
        public void TwoSystemsTracksJoinOnlyWhereATrainRunsOnBothOrTheRulesAllowIt()
        {
            RailRules.Current = RailRules.Default();
            Assert.That(TrainRoutes.TracksJoin(RailKind.Metro, RailKind.Metro), Is.True);
            Assert.That(TrainRoutes.TracksJoin(RailKind.Metro, RailKind.Commuter), Is.False, "metro and commuter track are kept apart");
            Assert.That(TrainRoutes.TracksJoin(RailKind.Commuter, RailKind.Metro), Is.False);
            Assert.That(TrainRoutes.TracksJoin(RailKind.Metro, RailKind.Heavy), Is.False);
            Assert.That(TrainRoutes.TracksJoin(RailKind.Metro, RailKind.LightRail), Is.False);
            Assert.That(TrainRoutes.TracksJoin(RailKind.LightRail, RailKind.Commuter), Is.False);
            Assert.That(TrainRoutes.TracksJoin(RailKind.Maglev, RailKind.HighSpeed), Is.False);
            // Some train runs on both: main lines, high speed onto them, rack trains onto adhesion track.
            Assert.That(TrainRoutes.TracksJoin(RailKind.Commuter, RailKind.Heavy), Is.True);
            Assert.That(TrainRoutes.TracksJoin(RailKind.Heavy, RailKind.HighSpeed), Is.True);
            Assert.That(TrainRoutes.TracksJoin(RailKind.Commuter, RailKind.Rack), Is.True, "a rack entry");
            Assert.That(TrainRoutes.TracksJoin(RailKind.Rack, RailKind.LightRail), Is.True);

            // A ruleset's tram-trains run onto the main line, so their track joins it.
            RailRules tramTrains = RailRules.Default();
            tramTrains.Kind(RailKind.LightRail).AlsoRunsOn = new[] { RailKind.Commuter };
            RailRules.Current = tramTrains;
            Assert.That(TrainRoutes.TracksJoin(RailKind.Commuter, RailKind.LightRail), Is.True);
            Assert.That(TrainRoutes.TracksJoin(RailKind.Metro, RailKind.Commuter), Is.False);

            // An explicit interchange (a link track for delivering metro trains), either way round.
            RailRules link = RailRules.Default();
            link.Kind(RailKind.Metro).JoinsWith = new[] { RailKind.Commuter };
            RailRules.Current = link;
            Assert.That(link.Interchange(RailKind.Commuter, RailKind.Metro), Is.True);
            Assert.That(TrainRoutes.TracksJoin(RailKind.Commuter, RailKind.Metro), Is.True);
            Assert.That(TrainRoutes.TracksJoin(RailKind.Metro, RailKind.Heavy), Is.False, "only the kinds it names");
            Assert.That(TrainRoutes.KindRunsOn(RailKind.Metro, RailKind.Commuter), Is.False, "joined, but no metro train runs on the main line");
            Assert.That(link.Kind(RailKind.Metro).Clone().JoinsWith, Is.EqualTo(new[] { RailKind.Commuter }));
        }

        // ------------------------------------------------------------ depots per system (#433)

        static TransportFacilityType Depot(string id) => TransportCatalog.Type(id);

        [Test]
        public void EachSystemRunsFromItsOwnDepot()
        {
            TransportFacilityType main = Depot("rail.depot"), metro = Depot("metro.depot"), under = Depot("metro.depot.underground");
            Assert.That(main, Is.Not.Null);
            Assert.That(metro, Is.Not.Null);
            Assert.That(LineKinds.RunsFrom(TransitMode.CommuterRail, main), Is.True);
            Assert.That(LineKinds.RunsFrom(TransitMode.HighSpeedRail, main), Is.True);
            Assert.That(LineKinds.RunsFrom(TransitMode.RackRailway, main), Is.True);
            Assert.That(LineKinds.RunsFrom(TransitMode.Metro, main), Is.False, "metro trains do not share a main-line depot");
            Assert.That(LineKinds.DepotReason(TransitMode.Metro, main), Is.EqualTo("A metro line runs from a metro depot."));
            Assert.That(LineKinds.RunsFrom(TransitMode.Metro, metro), Is.True);
            Assert.That(LineKinds.RunsFrom(TransitMode.CommuterRail, metro), Is.False);
            Assert.That(LineKinds.DepotReason(TransitMode.CommuterRail, metro), Is.Not.Null);
            Assert.That(LineKinds.RunsFrom(TransitMode.Metro, under), Is.True);
            Assert.That(LineKinds.RunsFrom(TransitMode.Maglev, Depot("maglev.depot")), Is.True);
            Assert.That(LineKinds.RunsFrom(TransitMode.Maglev, main), Is.False);
            Assert.That(LineKinds.RunsFrom(TransitMode.VacuumTube, Depot("tube.depot")), Is.True);
            Assert.That(LineKinds.RunsFrom(TransitMode.Bus, metro), Is.False);
            Assert.That(LineKinds.DepotReason(TransitMode.Bus, metro), Does.Contain("bus depot"));

            // An automatic line from the main-line depot no longer turns into a metro line.
            Assert.That(LineKinds.AutomaticFor(main)[0], Is.EqualTo(TransitMode.CommuterRail));
            Assert.That(LineKinds.AutomaticFor(main), Has.No.Member(TransitMode.Metro));
            Assert.That(LineKinds.AutomaticFor(main), Has.Member(TransitMode.RackRailway));
            Assert.That(LineKinds.AutomaticFor(metro), Is.EqualTo(new[] { TransitMode.Metro }));

            // A depot type without yards (a mod's from before) still runs every train, as rail depots did.
            var old = new TransportFacilityType { Id = "mod.depot", Kind = TransportFacilityKind.RailDepot, TrainBays = 4 };
            Assert.That(LineKinds.RunsFrom(TransitMode.Metro, old), Is.True);
            Assert.That(LineKinds.RunsFrom(TransitMode.HighSpeedRail, old), Is.True);
            Assert.That(DepotYards.BaysFor(old, TransitMode.Metro), Is.EqualTo(4));
        }

        [Test]
        public void ACombinedSiteHoldsEachSystemInItsOwnYard()
        {
            TransportFacilityType combined = Depot("metro.lightrail.depot");
            Assert.That(combined.Yards, Is.EqualTo(new[] { "metro", "light_rail" }));
            Assert.That(DepotYards.BaysFor(combined, TransitMode.Metro), Is.EqualTo(16));
            Assert.That(DepotYards.BaysFor(combined, TransitMode.LightRail), Is.EqualTo(8));
            Assert.That(DepotYards.BaysFor(combined, TransitMode.CommuterRail), Is.EqualTo(0));
            Assert.That(DepotYards.BaysFor(Depot("metro.depot"), TransitMode.Metro), Is.EqualTo(24), "one yard: all the depot's trains");
            Assert.That(LineKinds.AutomaticFor(combined), Is.EqualTo(new[] { TransitMode.Metro, TransitMode.LightRail }));
            Assert.That(DepotYards.MainSystem(combined), Is.EqualTo(RailKind.Metro));
        }

        [Test]
        public void AnUndergroundDepotIsDugLikeAnUndergroundStation()
        {
            TransportFacilityType under = Depot("metro.depot.underground");
            Assert.That(under.IsUndergroundDepot, Is.True);
            Assert.That(under.IsUndergroundStation, Is.True, "placed, dug, saved and shown in the underground view as a station's box");
            Assert.That(under.IsDepot, Is.True);
            Assert.That(under.IsStop, Is.False);
            Assert.That(under.PlatformMetres, Is.GreaterThan(100f), "its stabling roads");
            Assert.That(Depot("metro.depot").IsUndergroundStation, Is.False);
            Assert.That(Depot("rail.station.underground").IsUndergroundDepot, Is.False);
            Assert.That(TransportRules.Default().Cost(under.CostKey).FixedCents, Is.GreaterThan(TransportRules.Default().Cost(Depot("metro.depot").CostKey).FixedCents),
                "very expensive, before the ground it is dug in");
        }

        [Test]
        public void ADepotIsBuiltByItsSystemsOwner()
        {
            RailRules rules = RailRules.Default();
            rules.SetOwner(RailKind.Metro, TransportOwner.Municipal);
            rules.SetOwner(RailKind.Commuter, TransportOwner.State);
            RailRules.Current = rules;
            var transport = TransportRules.Default();
            transport.RailOwner = TransportOwner.State;
            Assert.That(transport.OwnerOf(Depot("metro.depot")), Is.EqualTo(TransportOwner.Municipal), "the city builds its metro depot");
            Assert.That(transport.OwnerOf(Depot("rail.depot")), Is.EqualTo(TransportOwner.State), "the main lines' depot is the state's");
            Assert.That(transport.OwnerOf(Depot("bus.depot")), Is.EqualTo(transport.BusOwner));
        }

        [Test]
        public void YardsAreCheckedWhenAPackageIsRead()
        {
            List<string> Problems(TransportFacilityType t)
            {
                var p = new List<string>();
                DepotYards.Check(t, p);
                return p;
            }

            Assert.That(Problems(Depot("metro.lightrail.depot")), Is.Empty);
            Assert.That(Problems(new TransportFacilityType { Kind = TransportFacilityKind.BusDepot, Yards = new[] { "metro" } }), Is.Not.Empty, "only a rail depot");
            Assert.That(Problems(new TransportFacilityType { Kind = TransportFacilityKind.RailDepot, Yards = new[] { "bus" } }), Is.Not.Empty, "a train kind");
            Assert.That(Problems(new TransportFacilityType { Kind = TransportFacilityKind.RailDepot, Yards = new[] { "metro", "subway" } }), Is.Not.Empty, "twice");
            Assert.That(Problems(new TransportFacilityType { Kind = TransportFacilityKind.RailDepot, Yards = new[] { "metro" }, YardBays = new[] { 4, 4 }, TrainBays = 8 }), Is.Not.Empty);
            Assert.That(Problems(new TransportFacilityType { Kind = TransportFacilityKind.RailDepot, Yards = new[] { "metro", "tram" }, TrainBays = 8, TramBays = 4, YardBays = new[] { 8, 4 } }), Is.Empty, "a tram yard beside a metro yard");
            Assert.That(Problems(new TransportFacilityType { Kind = TransportFacilityKind.RailDepot, Yards = new[] { "metro", "bus" }, TrainBays = 8 }), Is.Not.Empty, "buses have bus depots");
            Assert.That(Problems(new TransportFacilityType { Kind = TransportFacilityKind.RailDepot, Yards = new[] { "metro", "light_rail" }, YardBays = new[] { 6, 6 }, TrainBays = 8 }), Is.Not.Empty, "more than it holds");
            Assert.That(Problems(new TransportFacilityType { Kind = TransportFacilityKind.RailDepot, YardBays = new[] { 6 } }), Is.Not.Empty);
        }

        [Test]
        public void APackageMayGiveADepotItsYards()
        {
            var errors = new List<string>();
            TransportContent content = TransportContent.LoadBase(errors);
            Assert.That(errors, Is.Empty, string.Join("\n", errors));
            content.AddFile("test.toml", "catalog = \"facilities\"\n[\"mod.yard\"]\nname = \"Yard\"\nkind = \"rail-depot\"\nasset_id = \"a/b\"\ncost_key = \"rail_depot\"\n" +
                                         "width = 10.0\ndepth = 10.0\ntrain_bays = 10\nyards = [\"metro\", \"rack\"]\nyard_bays = [6, 4]\n", errors);
            Assert.That(errors, Is.Empty, string.Join("\n", errors));
            Assert.That(content.Facilities.Find("mod.yard").Yards, Is.EqualTo(new[] { "metro", "rack" }));

            var bad = new List<string>();
            content.AddFile("bad.toml", "catalog = \"facilities\"\n[\"mod.bad\"]\nname = \"Bad\"\nkind = \"rail-depot\"\nasset_id = \"a/b\"\ncost_key = \"rail_depot\"\n" +
                                        "width = 10.0\ndepth = 10.0\ntrain_bays = 10\nyards = [1, 2]\n", bad);
            Assert.That(bad, Is.Not.Empty, "yards are words");
        }

        // ------------------------------------------------------------ ski lifts and runs (#426)

        static WeatherState Weather(float wind = 2f, float gust = 4f, float snow = 100f) =>
            new WeatherState { Temperature = -3f, Visibility = 20_000f, WindSpeed = wind, WindGust = gust, SnowWater = snow };

        [Test]
        public void TheBaseGameHasChairliftsADragLiftAndAMagicCarpet()
        {
            RopewayType chair = RopewayCatalog.Type(RopewayCatalog.Chairlift), bubble = RopewayCatalog.Type(RopewayCatalog.DetachableChairlift);
            RopewayType tbar = RopewayCatalog.Type(RopewayCatalog.TBar), carpet = RopewayCatalog.Type(RopewayCatalog.MagicCarpet);
            Assert.That((chair.Kind, chair.Detachable, chair.OpenSeats, chair.CabinSeats), Is.EqualTo((RopewayKind.Chairlift, false, true, 4)));
            Assert.That((bubble.Kind, bubble.Detachable, bubble.Bubble, bubble.CabinSeats), Is.EqualTo((RopewayKind.Chairlift, true, true, 6)));
            Assert.That(bubble.LineSpeed, Is.GreaterThan(chair.LineSpeed * 2), "detachable chairs run fast between the stations");
            Assert.That((tbar.Kind, tbar.Travellers), Is.EqualTo((RopewayKind.DragLift, false)));
            Assert.That((carpet.Kind, carpet.Travellers, carpet.CabinAsset), Is.EqualTo((RopewayKind.MagicCarpet, false, (string)null)));
            Assert.That(chair.IsSkiLift && tbar.IsSkiLift && carpet.IsSkiLift, Is.True);
            Assert.That(RopewayCatalog.Type(RopewayCatalog.Gondola).IsSkiLift, Is.False);
            Assert.That(RopewayCatalog.Type(RopewayCatalog.Gondola).Travellers, Is.True);
            Assert.That(chair.CapacityPerHour, Is.InRange(1500, 2500));
            Assert.That(bubble.CapacityPerHour, Is.InRange(2400, 3200));
        }

        [Test]
        public void LiftsStopForTheWindAndSkiLiftsNeedSnow()
        {
            RopewayType chair = RopewayCatalog.Type(RopewayCatalog.Chairlift), tbar = RopewayCatalog.Type(RopewayCatalog.TBar);
            RopewayType gondola = RopewayCatalog.Type(RopewayCatalog.Gondola);
            int noon = 12 * 60;
            Assert.That(RopewayOperation.StatusOf(tbar, noon, Weather()), Is.EqualTo(RopewayStatus.Open));
            Assert.That(RopewayOperation.StatusOf(tbar, 20 * 60, Weather()), Is.EqualTo(RopewayStatus.Closed), "after hours");
            Assert.That(RopewayOperation.StatusOf(tbar, noon, Weather(gust: 25f)), Is.EqualTo(RopewayStatus.WindHold));
            Assert.That(RopewayOperation.StatusOf(tbar, noon, Weather(snow: 0f)), Is.EqualTo(RopewayStatus.NoSnow), "a drag lift pulls skiers on the snow");
            Assert.That(RopewayOperation.StatusOf(chair, noon, Weather(snow: 0f)), Is.EqualTo(RopewayStatus.Open), "hikers and bikers ride the chairs in summer");
            Assert.That(RopewayOperation.StatusOf(chair, noon, Weather(gust: 19f)), Is.EqualTo(RopewayStatus.WindHold), "open chairs stop sooner");
            Assert.That(RopewayOperation.StatusOf(gondola, noon, Weather(gust: 15f, snow: 0f)), Is.EqualTo(RopewayStatus.Open), "a gondola needs no snow");
            Assert.That(RopewayOperation.StatusOf(gondola, noon, Weather(gust: 30f, snow: 0f)), Is.EqualTo(RopewayStatus.WindHold), "and stops in a gale");
            Assert.That(tbar.HeadwayAt(noon, Weather(snow: 0f)), Is.EqualTo(0));
            Assert.That(tbar.HeadwayAt(noon, Weather()), Is.EqualTo(tbar.CabinIntervalSeconds));
            Assert.That(RopewayOperation.Describe(RopewayStatus.WindHold), Is.EqualTo("stopped for the wind"));
        }

        [Test]
        public void AMagicCarpetIsShortAndRunsOnRollersOverTheSnow()
        {
            RopewayType carpet = RopewayCatalog.Type(RopewayCatalog.MagicCarpet);
            float Slope(float x, float z) => z * 0.15f;
            RopewayLayout ok = RopewayLayout.Plan(carpet, new[] { (0f, 0f), (0f, 120f) }, Slope);
            Assert.That(ok.Problem, Is.Null);
            Assert.That(ok.Towers, Is.GreaterThanOrEqualTo(4), "rollers every 20 m or so");
            Assert.That(ok.Supports.Max(s => s.Y - s.Z * 0.15f), Is.LessThan(1.6f), "on the snow, not on towers");
            Assert.That(RopewayLayout.Plan(carpet, new[] { (0f, 0f), (0f, 300f) }, Slope).Problem, Is.EqualTo("The line is too long for this lift."));
            Assert.That(RopewayLayout.Plan(carpet, new[] { (0f, 0f), (0f, 120f) }, (x, z) => z * 0.4f).Problem, Is.Not.Null, "too steep for a carpet");
        }

        [Test]
        public void AChairliftClimbsAMountainside()
        {
            RopewayType chair = RopewayCatalog.Type(RopewayCatalog.Chairlift);
            float Mountainside(float x, float z) => z * 0.35f;
            RopewayLayout layout = RopewayLayout.Plan(chair, new[] { (0f, 0f), (0f, 1200f) }, Mountainside);
            Assert.That(layout.Problem, Is.Null);
            Assert.That(layout.Towers, Is.GreaterThan(3));
            Assert.That(SkiRuns.BesideLift(layout, Mountainside), Is.EqualTo(PisteGrade.Red), "a 35 % slope is a red run");
            Assert.That(SkiRuns.BesideLift(layout, (x, z) => z < 600f ? z * 0.2f : 120f + (z - 600f) * 0.5f), Is.EqualTo(PisteGrade.Black), "its steepest stretch");
            Assert.That(RopewayLayout.Plan(chair, new[] { (0f, 0f), (0f, 600f), (0f, 1200f) }, (x, z) => z * 0.35f).Problem, Is.Not.Null, "a ski lift has two stations");
        }

        [Test]
        public void RunsAreGradedByTheirSteepestStretch()
        {
            Assert.That(SkiRuns.Grade(0.10f), Is.EqualTo(PisteGrade.Green));
            Assert.That(SkiRuns.Grade(0.2f), Is.EqualTo(PisteGrade.Blue));
            Assert.That(SkiRuns.Grade(-0.35f), Is.EqualTo(PisteGrade.Red));
            Assert.That(SkiRuns.Grade(0.6f), Is.EqualTo(PisteGrade.Black));
            Assert.That(SkiRuns.Grade(1.2f), Is.EqualTo(PisteGrade.TooSteep));
            (float steepest, float drop) = SkiRuns.Survey(new[] { (0f, 300f, 0f), (0f, 280f, 100f), (0f, 230f, 200f), (0f, 220f, 300f) });
            Assert.That(steepest, Is.EqualTo(0.5f).Within(1e-4f));
            Assert.That(drop, Is.EqualTo(80f).Within(1e-4f));
            Assert.That(SkiRuns.Survey(new[] { (0f, 0f, 0f) }), Is.EqualTo((0f, 0f)));
            Assert.That(SkiRuns.Skiable(10f), Is.False);
            Assert.That(SkiRuns.Skiable(40f), Is.True);
            Assert.That(SkiRuns.Skiable(0f, snowmaking: true, temperatureC: -5f), Is.True, "snow cannons in the cold");
            Assert.That(SkiRuns.Skiable(0f, snowmaking: true, temperatureC: 3f), Is.False);
        }

        // ------------------------------------------------------------ second round: rack systems, looks, airlocks, power

        [Test]
        public void EachRackSystemHasItsPresetGradeSpeedAndPrice()
        {
            RailRules rules = RailRules.Default();
            RailRules.Current = rules;
            Assert.That(rules.RackSystems.Select(r => r.Key), Is.EqualTo(new[] { "abt", "strub", "riggenbach", "locher" }));
            List<RailCrossSection> rack = RailPresets.BuiltIn(rules).Where(s => s.Kind == RailKind.Rack).ToList();
            Assert.That(rack.All(s => rules.RackSystem(s.RackSystem) != null && s.Id.EndsWith("-" + s.RackSystem)), Is.True);
            RailCrossSection Of(string key) => rack.First(s => s.RackSystem == key && s.TrackCount == 1 && s.GaugeMm == RailRules.MetreGaugeMm && s.Electrification == Electrification.None);
            Assert.That(rules.MaxGradeOf(Of("locher")), Is.EqualTo(0.48f), "Pilatus");
            Assert.That(rules.MaxGradeOf(Of("abt")), Is.EqualTo(0.25f));
            Assert.That(Of("locher").SpeedLimit, Is.LessThan(Of("abt").SpeedLimit), "slower on the steepest rack");
            Assert.That(Of("riggenbach").SpeedLimit * 3.6f, Is.EqualTo(20f).Within(0.1f));
            Assert.That(rules.CostPerMetreCents(Of("locher")), Is.GreaterThan(rules.CostPerMetreCents(Of("abt"))));
            Assert.That(Of("locher").Clone().RackSystem, Is.EqualTo("locher"), "a copy keeps its rack");
            Assert.That(rules.MaxGradeOf(rack[0].Clone().Mirrored()), Is.EqualTo(rules.MaxGradeOf(rack[0])));
            Assert.That(RailPresets.DefaultId(RailKind.Rack, 2, Electrification.Overhead, rules), Does.EndWith("-abt"));
            Assert.That(RailPresets.Get(RailPresets.DefaultId(RailKind.Rack, 2, Electrification.Overhead, rules)), Is.Not.Null);
            Assert.That(rules.MaxGradeOf(RailPresets.Compose(RailKind.Commuter, 2, Electrification.Overhead, rules)), Is.EqualTo(rules.Kind(RailKind.Commuter).MaxGrade));
            Assert.That(rules.Clone().RackSystems.Count, Is.EqualTo(4));
        }

        [Test]
        public void FutureRailHasItsOwnLookAndTheTubeNeedsAirlocks()
        {
            RailRules.Current = RailRules.Default();
            Assert.That(RailRules.Current.LookOf(RailKind.Maglev), Is.EqualTo(TrackLook.Guideway));
            Assert.That(RailRules.Current.LookOf(RailKind.VacuumTube), Is.EqualTo(TrackLook.Tube));
            Assert.That(RailRules.Current.LookOf(RailKind.Commuter), Is.EqualTo(TrackLook.Ballasted));
            TransportFacilityType tube = TransportCatalog.Type("tube.station"), plain = TransportCatalog.Type("rail.station");
            Assert.That(tube.Airlocks, Is.EqualTo(4));
            Assert.That(RailStations.CallsAt(tube, TransitMode.VacuumTube), Is.True);
            Assert.That(RailStations.CallsAt(plain, TransitMode.VacuumTube), Is.False, "pods dock only at airlocks");
            Assert.That(RailStations.CallsAt(plain, TransitMode.Maglev), Is.True);
            Assert.That(RailStations.Surface(), Has.No.Member(tube), "ordinary lines are not given the tube's station");
        }

        [Test]
        public void GuidewaysDrawFromTheCitysGridAtCruisingSpeed()
        {
            RailRules.Current = RailRules.Default();
            var maglev = new TransitVehicleType { Id = "t.maglev", Mode = TransitMode.Maglev, MaxSpeedKmh = 430f, WireWhPerKm = 30_000, UsesWire = true };
            long watts = Traction.GuidewayWatts(maglev, 1);
            Assert.That(watts, Is.EqualTo(30_000L * 258));
            Assert.That(watts / 1_000_000, Is.InRange(6, 10), "a Transrapid draws some 8 MW");
            Assert.That(Traction.GuidewayWatts(maglev, 0), Is.EqualTo(0));
            Assert.That(Traction.GuidewayWatts(new TransitVehicleType { Mode = TransitMode.Metro, MaxSpeedKmh = 80f, WireWhPerKm = 10_000 }, 1), Is.EqualTo(0), "a metro draws through its depot's wires");
        }

        [Test]
        public void DepotsComeInSizesAndCombinedSitesTakeTrams()
        {
            TransportFacilityType small = Depot("metro.depot.small"), large = Depot("metro.depot.large"), tram = Depot("metro.tram.depot");
            Assert.That(small.TrainBays, Is.LessThan(Depot("metro.depot").TrainBays));
            Assert.That(large.TrainBays, Is.GreaterThan(Depot("metro.depot").TrainBays));
            Assert.That(large.Width * large.Depth, Is.GreaterThan(small.Width * small.Depth));
            Assert.That(large.PowerKw, Is.GreaterThan(small.PowerKw));
            Assert.That(large.NoiseDb, Is.GreaterThan(small.NoiseDb));
            Assert.That(Depot("metro.depot.underground").NoiseDb, Is.EqualTo(0f), "quiet at the street");
            Assert.That(LineKinds.RunsFrom(TransitMode.Tram, tram), Is.True);
            Assert.That(LineKinds.RunsFrom(TransitMode.Metro, tram), Is.True);
            Assert.That(LineKinds.RunsFrom(TransitMode.LightRail, tram), Is.False);
            Assert.That(DepotYards.BaysFor(tram, TransitMode.Tram), Is.EqualTo(10));
            Assert.That(DepotYards.BaysFor(tram, TransitMode.Metro), Is.EqualTo(16));
            Assert.That(DepotYards.MainSystem(tram), Is.EqualTo(RailKind.Metro));

            Assert.That(DepotYards.SharesDepot(TransitMode.Metro, Depot("rail.depot")), Is.True, "an old metro line from the train depot is pointed out");
            Assert.That(DepotYards.SharesDepot(TransitMode.CommuterRail, Depot("rail.depot")), Is.False);
            Assert.That(DepotYards.SharesDepot(TransitMode.Bus, Depot("bus.depot")), Is.False);

            Core.Traffic.NoiseLine noise = DepotYards.NoiseOf(Depot("metro.depot"), 100f, 10f, 50f, 0f);
            Assert.That(noise.X1 - noise.X0, Is.EqualTo(Depot("metro.depot").Width).Within(0.01f), "along the yard's length");
            Assert.That(noise.Z0, Is.EqualTo(50f).Within(0.01f));
            Assert.That(noise.PowerDb, Is.LessThan(Depot("metro.depot").NoiseDb), "spread over the line");
        }

        // ------------------------------------------------------------ ski runs, snowmaking, the resort

        [Test]
        public void ARunIsLaidDownhillAndGradedBySteepestStretch()
        {
            float Hill(float x, float z) => 500f - z * 0.3f;
            SkiRuns.Plan red = SkiRuns.Lay(new[] { (0f, 0f), (0f, 400f), (100f, 800f) }, Hill, snowmaking: false);
            Assert.That(red.Problem, Is.Null);
            Assert.That(red.Grade, Is.EqualTo(PisteGrade.Blue).Or.EqualTo(PisteGrade.Red));
            Assert.That(red.DropMetres, Is.EqualTo(240f).Within(0.5f));
            Assert.That(red.Points.Count, Is.EqualTo(3));
            Assert.That(red.SnowmakingWatts, Is.EqualTo(0));

            SkiRuns.Plan snow = SkiRuns.Lay(new[] { (0f, 0f), (0f, 400f) }, Hill, snowmaking: true);
            Assert.That(snow.BuildCents, Is.GreaterThan(SkiRuns.Lay(new[] { (0f, 0f), (0f, 400f) }, Hill, false).BuildCents + SkiRuns.PumpHouseCents - 1));
            Assert.That(snow.SnowmakingWatts, Is.EqualTo(400L * SkiRuns.SnowmakingWattsPerMetre));

            Assert.That(SkiRuns.Lay(new[] { (0f, 400f), (0f, 0f) }, Hill, false).Problem, Does.Contain("downhill"), "drawn from the foot up");
            Assert.That(SkiRuns.Lay(new[] { (0f, 0f), (0f, 50f) }, Hill, false).Problem, Does.Contain("100 m"));
            Assert.That(SkiRuns.Lay(new[] { (0f, 0f) }, Hill, false).Problem, Is.Not.Null);
            Assert.That(SkiRuns.Lay(new[] { (0f, 0f), (0f, 300f) }, (x, z) => 500f - z * 1.5f, false).Problem, Does.Contain("steep"));
            Assert.That(SkiRuns.Lay(new[] { (0f, 0f), (0f, 300f), (0f, 600f) }, (x, z) => z < 300f ? 500f - z * 0.3f : 410f + (z - 300f) * 0.2f, false).Problem,
                Is.Not.Null, "it climbs on the way down");
            Assert.That(SkiRuns.Lay(Enumerable.Range(0, 20).Select(i => (0f, i * 40f)).ToList(), Hill, false).Problem, Is.Not.Null, "too many bends");
        }

        [Test]
        public void SnowmakingRunsInTheColdAndKeepsTheLiftsGoing()
        {
            Assert.That(SkiRuns.MakingSnow(-5f, 10f), Is.True);
            Assert.That(SkiRuns.MakingSnow(-5f, 100f), Is.False, "a deep base: the guns rest");
            Assert.That(SkiRuns.MakingSnow(1f, 0f), Is.False, "too warm");
            RopewayType tbar = RopewayCatalog.Type(RopewayCatalog.TBar);
            var bare = new WeatherState { Temperature = 0f, Visibility = 20_000f, WindSpeed = 2f, WindGust = 4f, SnowWater = 0f };
            Assert.That(RopewayOperation.StatusOf(tbar, 12 * 60, bare), Is.EqualTo(RopewayStatus.NoSnow));
            Assert.That(RopewayOperation.StatusOf(tbar, 12 * 60, bare, snowmaking: true), Is.EqualTo(RopewayStatus.Open), "made snow on its run");
            var warm = bare;
            warm.Temperature = 12f;
            Assert.That(RopewayOperation.StatusOf(tbar, 12 * 60, warm, snowmaking: true), Is.EqualTo(RopewayStatus.NoSnow), "made snow melts");
        }

        [Test]
        public void AResortDrawsTouristsAndSellsLiftPasses()
        {
            RopewayType chair = RopewayCatalog.Type(RopewayCatalog.DetachableChairlift), tbar = RopewayCatalog.Type(RopewayCatalog.TBar);
            Core.Services.AttractionSpec winter = SkiRuns.Attraction(chair, new[] { 1200f, 2500f }, snow: true);
            Core.Services.AttractionSpec few = SkiRuns.Attraction(chair, new float[0], snow: true);
            Assert.That(winter.Points, Is.GreaterThan(few.Points), "more runs, more skiers");
            Assert.That(winter.TicketCents, Is.EqualTo(chair.LiftPassCents));
            Assert.That(winter.Check("test"), Is.Null);
            Core.Services.AttractionSpec summer = SkiRuns.Attraction(chair, new[] { 1200f }, snow: false);
            Assert.That(summer.Kind, Is.EqualTo(Core.Services.AttractionKind.Park), "hikers and bikers");
            Assert.That(summer.TicketCents, Is.EqualTo(chair.LiftPassCents / 2));
            Assert.That(SkiRuns.Attraction(tbar, new[] { 800f }, snow: false), Is.Null, "a drag lift is shut in summer");
            Assert.That(SkiRuns.Attraction(RopewayCatalog.Type(RopewayCatalog.Gondola), null, snow: true), Is.Null, "an urban gondola is no resort");
            Assert.That(tbar.LiftPassCents, Is.GreaterThan(0));

            Assert.That(SkiRuns.MountainLine(30f), Is.Null, "too low to be worth the trip");
            Core.Services.AttractionSpec rigi = SkiRuns.MountainLine(1300f);
            Assert.That(rigi.Points, Is.EqualTo(280));
            Assert.That(rigi.TicketCents, Is.EqualTo(SkiRuns.MountainTicketCents));
            Assert.That(rigi.Check("test"), Is.Null);

            var keys = new[]
            {
                new Core.People.Attraction { Source = Core.People.AttractionSource.SkiLift, Id = 1 }.Key,
                new Core.People.Attraction { Source = Core.People.AttractionSource.MountainRailway, Id = 1 }.Key,
                new Core.People.Attraction { Source = Core.People.AttractionSource.AirTour, Id = 1 }.Key,
                new Core.People.Attraction { Source = Core.People.AttractionSource.Service, Id = 1 }.Key,
                new Core.People.Attraction { Source = Core.People.AttractionSource.Landmark, Id = 1 }.Key,
            };
            Assert.That(keys.Distinct().Count(), Is.EqualTo(keys.Length), "every source keeps its own keys");
        }

        // ------------------------------------------------------------ third round

        [Test]
        public void GondolasHoldForTheWindAtTheirTypesThreshold()
        {
            RopewayType gondola = RopewayCatalog.Type(RopewayCatalog.Gondola), tricable = RopewayCatalog.Type(RopewayCatalog.Tricable);
            Assert.That(gondola.WindHoldMs, Is.EqualTo(20f), "from cable-cars.toml");
            Assert.That(tricable.WindHoldMs, Is.GreaterThan(gondola.WindHoldMs), "steadier on its track ropes");
            WeatherState gusty = Weather(wind: 12f, gust: 22f, snow: 0f);
            Assert.That(RopewayOperation.StatusOf(gondola, 12 * 60, gusty), Is.EqualTo(RopewayStatus.WindHold));
            Assert.That(RopewayOperation.StatusOf(tricable, 12 * 60, gusty), Is.EqualTo(RopewayStatus.Open));
            Assert.That(gondola.HeadwayAt(12 * 60, gusty), Is.EqualTo(0), "no cabins leave");
            Assert.That(RopewayOperation.StatusOf(gondola, 12 * 60, gusty), Is.EqualTo(RopewayOperation.StatusOf(gondola, 12 * 60, gusty)), "the same weather, the same answer");
            Assert.That(RopewayOperation.StatusOf(gondola, 3 * 60, gusty), Is.EqualTo(RopewayStatus.Closed), "closed at night whatever the wind");

            // The notice: once when it stops, once when it runs again.
            Assert.That(RopewayOperation.WindHoldChange(false, true), Is.EqualTo(1));
            Assert.That(RopewayOperation.WindHoldChange(true, true), Is.EqualTo(0));
            Assert.That(RopewayOperation.WindHoldChange(true, false), Is.EqualTo(-1));
            Assert.That(RopewayOperation.WindHoldChange(false, false), Is.EqualTo(0));
        }

        [Test]
        public void TheLineToolCanSayWhichDepotsServeAKind()
        {
            Assert.That(DepotYards.KindsOf(Depot("metro.tram.depot")), Is.EqualTo(new[] { TransitMode.Tram, TransitMode.Metro }), "in the line tool's order");
            Assert.That(DepotYards.KindsOf(Depot("rail.depot")), Has.Member(TransitMode.CommuterRail).And.No.Member(TransitMode.Metro));
            Assert.That(DepotYards.KindsOf(Depot("bus.stop")), Is.Empty, "not a depot");
            List<string> metro = DepotYards.DepotsFor(TransitMode.Metro, TransportCatalog.Types).Select(t => t.Id).ToList();
            Assert.That(metro, Is.EqualTo(new[] { "metro.depot.small", "metro.depot", "metro.depot.large", "metro.depot.underground", "metro.lightrail.depot", "metro.tram.depot" }));
            Assert.That(DepotYards.DepotsFor(TransitMode.Tram, TransportCatalog.Types).Select(t => t.Id), Is.EqualTo(new[] { "tram.depot", "metro.tram.depot" }));
            Assert.That(DepotYards.DepotsFor(TransitMode.Maglev, TransportCatalog.Types).Select(t => t.Id), Is.EqualTo(new[] { "maglev.depot" }));
        }

        [Test]
        public void SkiersRideTheLiftAgainAndAgain()
        {
            RopewayType chair = RopewayCatalog.Type(RopewayCatalog.Chairlift);
            Assert.That(SkiRuns.LiftRides(SkiRuns.Attraction(chair, new[] { 1000f }, snow: true), 100), Is.EqualTo(800));
            Assert.That(SkiRuns.LiftRides(SkiRuns.Attraction(chair, new[] { 1000f }, snow: false), 100), Is.EqualTo(200), "up and down in summer");
            Assert.That(SkiRuns.LiftRides(null, 100), Is.EqualTo(0));
            Assert.That(SkiRuns.LiftRides(SkiRuns.Attraction(chair, null, snow: true), 0), Is.EqualTo(0));
            Assert.That(SkiRuns.Attraction(chair, null, snow: true).ClosesInStorms, Is.True);
        }

        [Test]
        public void TrackAppearsInItsEra()
        {
            RailRules rules = RailRules.Default();
            RailCrossSection Of(RailKind kind, string rack = null) =>
                RailPresets.BuiltIn(rules).First(s => s.Kind == kind && (rack == null || s.RackSystem == rack));
            Assert.That(rules.AvailableYear(Of(RailKind.Commuter)), Is.EqualTo(0), "always");
            Assert.That(rules.AvailableYear(Of(RailKind.Maglev)), Is.EqualTo(2004));
            Assert.That(rules.AvailableYear(Of(RailKind.VacuumTube)), Is.EqualTo(2045));
            Assert.That(rules.AvailableYear(Of(RailKind.Rack, "riggenbach")), Is.EqualTo(1871));
            Assert.That(rules.AvailableYear(Of(RailKind.Rack, "strub")), Is.EqualTo(1898), "the rack system's year when later than rack track's");
            Assert.That(rules.InEra(Of(RailKind.VacuumTube), 2026), Is.False);
            Assert.That(rules.InEra(Of(RailKind.VacuumTube), 2045), Is.True);
            Assert.That(rules.InEra(Of(RailKind.Maglev), 2026), Is.True, "offered at the default start");
            Assert.That(rules.Clone().AvailableYear(Of(RailKind.Rack, "locher")), Is.EqualTo(1889));
        }
    }
}
