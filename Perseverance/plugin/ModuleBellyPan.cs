using KSP.Localization;
using MSLCuriosity;
using UnityEngine;
namespace MSLPerseverance
{
    // The belly pan over the ACA bay (MSL_Perseverance_BellyPan). A physicsless component in the rover's model until
    // its decoupler fires; then it lets go of the rover model and drops away as its own debris vessel. It is never
    // refitted: once it is off, the sample handling arm stays free (ModuleSampleHandling.PanOn).
    public class ModulePerseveranceBellyPan : ModuleDecouple
    {
        public override void OnDecouple()
        {
            if (isDecoupled) return;
            if (HighLogic.LoadedSceneIsFlight)
            {
                if (vessel == null || vessel.packed) return;
                // as Ingenuity: out of the rover model first, then the stock decoupler promotes and detaches the part
                ModuleCuriosityComponent c = part.FindModuleImplementing<ModuleCuriosityComponent>();
                if (c != null) c.Release();
            }
            base.OnDecouple();
            if (HighLogic.LoadedSceneIsFlight && isDecoupled && vessel != null && vessel.rootPart == part)
            {
                vessel.vesselName = Localizer.Format("#MSL_Perseverance_MSL_Perseverance_BellyPan_title");
                vessel.vesselType = VesselType.Debris;
            }
        }
    }
}
