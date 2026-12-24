// A sealed Perseverance sample tube on its own (dropped by ModuleSampleHandling): says where its sample was cored.
// The tube is small and light, so its rigid body uses continuous collision detection to stay on top of the ground.
using UnityEngine;
namespace MSLPerseverance
{
    public class ModuleSampleTube : PartModule
    {
        [KSPField(isPersistant = true)] public string body = "", biome = "";
        [KSPField(isPersistant = true)] public double sealedUT = -1;
        [KSPField(guiActive = true, guiActiveEditor = false, guiName = "#MSL_Perseverance_UI_Sample")] public string sample = "";

        public override void OnStart(StartState state)
        {
            base.OnStart(state);
            Refresh();
        }
        public void SetSample(string b, string bm, double ut) { body = b ?? ""; biome = bm ?? ""; sealedUT = ut; Refresh(); }
        void Refresh()
        {
            if (body == "") sample = MSL.Localization.Text.Get("#MSL_Perseverance_UI_tube_empty");
            else
            {
                CelestialBody b = FlightGlobals.GetBodyByName(body);
                sample = (b == null ? biome : ScienceUtil.GetBiomedisplayName(b, biome)) + " (" + (b == null ? body : KSP.Localization.Localizer.Format("<<1>>", b.displayName)) + ")";
            }
        }
        public void FixedUpdate()
        {
            Rigidbody rb = part.rb;
            if (rb != null && !rb.isKinematic && rb.collisionDetectionMode != CollisionDetectionMode.ContinuousDynamic) rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
        }
        public override string GetInfo() { return MSL.Localization.Text.Get("#MSL_Perseverance_UI_tube_info"); }
    }
}
