// The device's heat on one scale (ThermalScale): an iPhone's thermal state, read through the capture package's iOS
// plug-in, goes into a keyframe's `thermal.status` on the scale Android's PowerManager uses, so the field means the same
// on every device. iPhones sent no thermal state at all (review of the iOS clients, 2026-12-02, U-13).

using NUnit.Framework;

namespace Companion.Capture.Tests
{
    public class ThermalScaleTests
    {
        [Test]
        public void IosThermalStates_AreOnAndroidsScale()
        {
            // NSProcessInfoThermalState: 0 nominal, 1 fair, 2 serious, 3 critical.
            Assert.AreEqual(ThermalScale.None, ThermalScale.FromIos(0), "nominal: not throttled");
            Assert.AreEqual(ThermalScale.Light, ThermalScale.FromIos(1), "fair: a little warm, nothing the person notices");
            Assert.AreEqual(ThermalScale.Severe, ThermalScale.FromIos(2), "serious: performance suffers, as Android's severe");
            Assert.AreEqual(ThermalScale.Critical, ThermalScale.FromIos(3), "critical");
            Assert.AreEqual(0, ThermalScale.None);
            Assert.AreEqual(1, ThermalScale.Light);
            Assert.AreEqual(3, ThermalScale.Severe);
            Assert.AreEqual(4, ThermalScale.Critical, "PowerManager.THERMAL_STATUS_CRITICAL");
        }

        [Test]
        public void AStateIosDoesNotHave_GivesNoStatus()
        {
            Assert.IsNull(ThermalScale.FromIos(-1), "the plug-in's stand-in reads nothing");
            Assert.IsNull(ThermalScale.FromIos(4));
            Assert.IsNull(ThermalScale.FromIos(int.MinValue));
        }

        [Test]
        public void EveryStatus_HasTheNameARecordUses()
        {
            string[] names = { "none", "light", "moderate", "severe", "critical", "emergency", "shutdown" };
            for (int status = 0; status < names.Length; status++) Assert.AreEqual(names[status], ThermalScale.Name(status));
            Assert.AreEqual("unknown", ThermalScale.Name(7));
            Assert.AreEqual("unknown", ThermalScale.Name(-1));
            // No iOS state is named "moderate": iOS has no step between fair and serious.
            for (int state = 0; state <= 3; state++) Assert.AreNotEqual("moderate", ThermalScale.Name(ThermalScale.FromIos(state).Value));
        }
    }
}
