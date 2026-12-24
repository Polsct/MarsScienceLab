using System.Collections;
using KSP.Localization;
using MSLCuriosity;
using UnityEngine;

namespace MSLPerseverance
{
    // Ingenuity's debris shield (MSL_Ingenuity_Shield): its own part on the rover's IngenuityShield node, a physicsless
    // component in the rover's model until it is jettisoned. Then the decoupler fires and it drops under the belly as a
    // debris vessel, as on sol 30. Fired from the helicopter's menu (ModuleIngenuity.DropShield) or its own, out of
    // staging so the EDL stack never drops it. The helicopter cannot be deployed while it is on.
    public class ModuleIngenuityShield : ModuleDecouple
    {
        public override void OnDecouple()
        {
            if (isDecoupled) return;
            if (HighLogic.LoadedSceneIsFlight)
            {
                // its own menu (or staging, if the player turned it on) keeps the helicopter's rule: rover landed and still
                if (vessel == null || vessel.packed || !vessel.Landed || vessel.srfSpeed > 0.05)
                {
                    ScreenMessages.PostScreenMessage(Localizer.Format("#MSL_Perseverance_UI_Ingenuity_deploy_landed"), 4f, ScreenMessageStyle.UPPER_CENTER);
                    return;
                }
                // as the belly pan: out of the rover model first, then the stock decoupler promotes and detaches it
                ModuleCuriosityComponent c = part.FindModuleImplementing<ModuleCuriosityComponent>();
                if (c != null) c.Release();
                // its flange sits in the belly's collider (9 mm): no contact until it has fallen clear, or it is thrown off.
                // The stowed helicopter inside its hull has no contact of its own (ModuleIngenuity.Solid).
                if (part.parent != null) StartCoroutine(FallClear(part.parent.transform));
            }
            base.OnDecouple();
            if (HighLogic.LoadedSceneIsFlight && isDecoupled && vessel != null && vessel.rootPart == part)
            {
                vessel.vesselName = Localizer.Format("#MSL_Perseverance_MSL_Ingenuity_Shield_title");
                vessel.vesselType = VesselType.Debris;
            }
        }

        const float Clear = 0.03f;                        // m
        IEnumerator FallClear(Transform rover)
        {
            Collider[] own = part.GetComponentsInChildren<Collider>(true);
            Vector3 at = rover.InverseTransformPoint(part.transform.position);
            foreach (Collider c in own) c.isTrigger = true;
            while (rover != null && (rover.InverseTransformPoint(part.transform.position) - at).magnitude < Clear) yield return new WaitForFixedUpdate();
            foreach (Collider c in own) if (c != null) c.isTrigger = false;
        }

        public void Jettison() { if (!isDecoupled) Decouple(); }
    }
}
