using NUnit.Framework;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Rail;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Tests
{
    /// <summary>Which trains run on which railway: kind of line, gauge and power.</summary>
    public class TrainRoutesTests
    {
        const int Standard = RailRules.StandardGaugeMm, Iberian = RailRules.IberianGaugeMm;

        static TransitVehicleType T(string id) => TransitVehicleCatalog.Type(id);

        static byte Lane(RailKind kind) => (byte)(kind + 1);

        [Test]
        public void HighSpeedTrainsRunOnMainLinesButMainLineTrainsNeverOnHighSpeedLines()
        {
            Assert.That(TrainRoutes.KindRunsOn(RailKind.HighSpeed, RailKind.HighSpeed), Is.True);
            Assert.That(TrainRoutes.KindRunsOn(RailKind.HighSpeed, RailKind.Heavy), Is.True);
            Assert.That(TrainRoutes.KindRunsOn(RailKind.HighSpeed, RailKind.Commuter), Is.True);
            Assert.That(TrainRoutes.KindRunsOn(RailKind.Heavy, RailKind.HighSpeed), Is.False);
            Assert.That(TrainRoutes.KindRunsOn(RailKind.Commuter, RailKind.HighSpeed), Is.False);
            Assert.That(TrainRoutes.KindRunsOn(RailKind.Heavy, RailKind.Commuter), Is.True);
            Assert.That(TrainRoutes.KindRunsOn(RailKind.Metro, RailKind.Heavy), Is.False);
            Assert.That(TrainRoutes.KindRunsOn(RailKind.Heavy, RailKind.Metro), Is.False);
        }

        [Test]
        public void AHeavyTrainOfTheRightGaugeStillStaysOffAHighSpeedLine()
        {
            TransitVehicleType intercity = T("intercity.loco");
            Assert.That(TrainRoutes.CanRun(intercity, Standard, Lane(RailKind.HighSpeed), Standard, wired: true, thirdRail: false, gaugeChanger: false), Is.False);
            Assert.That(TrainRoutes.CanRun(intercity, Standard, Lane(RailKind.Heavy), Standard, true, false, false), Is.True);
        }

        [Test]
        public void HighSpeedTrainsNeedTheirGaugeOnMainLines()
        {
            TransitVehicleType hs = T("highspeed.8car");
            Assert.That(TrainRoutes.CanRun(hs, Standard, Lane(RailKind.Heavy), Standard, true, false, false), Is.True);
            Assert.That(TrainRoutes.CanRun(hs, Standard, Lane(RailKind.Heavy), Iberian, true, false, false), Is.False, "Iberian-gauge main line");
            Assert.That(TrainRoutes.CanRun(hs, Standard, Lane(RailKind.HighSpeed), Standard, true, false, false), Is.True);
        }

        [Test]
        public void OnlyVariableGaugeTrainsPassAGaugeChangerAndThenRunOnBothGauges()
        {
            TransitVehicleType fixedGauge = T("highspeed.8car"), variable = T("highspeed.variable");
            Assert.That(variable.SecondGaugeMm, Is.EqualTo(Iberian));
            Assert.That(TrainRoutes.CanRun(fixedGauge, Standard, 0, Standard, false, false, gaugeChanger: true), Is.False);
            Assert.That(TrainRoutes.CanRun(variable, Standard, 0, Standard, false, false, gaugeChanger: true), Is.True);
            Assert.That(TrainRoutes.CanRun(variable, Standard, Lane(RailKind.HighSpeed), Standard, true, false, false), Is.True);
            Assert.That(TrainRoutes.CanRun(variable, Standard, Lane(RailKind.Heavy), Iberian, true, false, false), Is.True, "past the changer, on Iberian main lines");
        }

        [Test]
        public void ElectricTrainsNeedTheirPowerDieselsDoNot()
        {
            Assert.That(TrainRoutes.PowerFits(EnergySource.OverheadWire, EnergySource.None, wired: false, thirdRail: false, gaugeChanger: false), Is.False);
            Assert.That(TrainRoutes.PowerFits(EnergySource.OverheadWire, EnergySource.Diesel, false, false, false), Is.True, "bi-mode");
            Assert.That(TrainRoutes.PowerFits(EnergySource.ThirdRail, EnergySource.None, false, true, false), Is.True);
            Assert.That(TrainRoutes.PowerFits(EnergySource.Diesel, EnergySource.None, false, false, false), Is.True);

            TransitVehicleType metro = T("metro.4car");
            Assert.That(TrainRoutes.CanRun(metro, Standard, Lane(RailKind.Metro), Standard, false, true, false), Is.True);
            Assert.That(TrainRoutes.CanRun(metro, Standard, Lane(RailKind.Metro), Standard, true, false, false), Is.False, "no shoes on an overhead line");
        }

        [Test]
        public void TrainsWithoutAGaugeOfTheirOwnTakeTheRulesGauge()
        {
            var rules = RailRules.Current;
            TransitVehicleType emu = T("commuter.emu4");
            Assert.That(emu.GaugeMm, Is.Zero);
            Assert.That(TrainRoutes.GaugeOf(emu, rules), Is.EqualTo(rules.Kind(RailKind.Commuter).GaugeMm));
            Assert.That(TrainRoutes.GaugeOf(T("highspeed.8car"), rules), Is.EqualTo(Standard));
            Assert.That(emu.Cars, Is.EqualTo(4));
            Assert.That(emu.CarMetres, Is.EqualTo(25f).Within(0.01f));
            Assert.That(T("intercity.loco").MiddleAssetId, Does.EndWith("high-speed-coach"));
        }
    }
}
