// Robotic-arm science sequences on the articulated rig:
//   unstow / stow
//   MAHLI     survey image at 25 cm, close-up at 5 cm standoff (no contact)
//   APXS      contact placement, integration
//   DRT       contact placement, brushing
//   drill     preload, rotary-percussive drilling, retract, CHIMRA sieving, portion drop into CheMin, then SAM
// Every tool is placed from one elbow-up pose family, the turret turning the tool to point down. The approach stops
// 10 cm above the ground; the descent is straight down at fixed tool pitch and ends on contact (or the MAHLI
// standoff), so it follows the real terrain. Times are GAME.
// The poses, placements and turret contact geometry below are Curiosity's; a rover whose rig MODULE carries an ARM_OPS
// node (LoadArmOps) replaces them with its own.
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
namespace MSLCuriosity
{
    public partial class ModuleCuriosityRig
    {
        static readonly string[] armJoints = { "Arm_Azimuth", "Arm_Elevation", "Arm_Elbow", "Arm_Wrist", "Arm_Turret" };
        protected const int AZ = 0, EL = 1, EB = 2, WR = 3, TU = 4;
        // shoulder azimuth, shoulder elevation, elbow, wrist, turret (hinge deg; 0 = working pose = ready)
        protected float[] PoseReady = { 0, 0, 0, 0, 0 };
        // part.cfg touchRotation, elbow 3 deg open (at -70 the wrist tube sits inside the body)
        float[] PoseStow = { -90, -15, -67, 89, -32 };
        // stow <-> ready waypoint, so the upper arm swings clear of the body's front face
        float[] PoseStowVia = { -15, -15, 0, 4, -2 };
        protected class Placement { public float[] pose; public float[] perCm; public Placement(float[] p, float[] d) { pose = p; perCm = d; } }
        // tool down, contact point 10 cm (MAHLI 25 cm) above flat ground 2.25 m ahead of the rover origin;
        // perCm: elevation, elbow, wrist per cm straight down (pitch el+elbow+wrist unchanged)
        protected Placement PlaceMahli = new Placement(new float[] { 0, -30, 167.5f, 125, -58.9f }, new float[] { .524f, -.148f, -.375f });
        protected Placement PlaceApxs = new Placement(new float[] { 0, -20, 160, 127.5f, 50.4f }, new float[] { .566f, -.299f, -.267f });
        Placement PlaceDrt = new Placement(new float[] { 0, -25, 165, 122.5f, -109.9f }, new float[] { .55f, -.229f, -.321f });
        protected Placement PlaceDrill = new Placement(new float[] { 0, -20, 162.5f, 125, -175 }, new float[] { .577f, -.314f, -.263f });
        // CHIMRA portion end pointing down 8 cm over the deck inlets
        static readonly float[] PoseCheMin = { 28, -77, -8, -27.5f, 108.9f };
        static readonly float[] PoseSam = { 47.8f, -79.8f, -10, -3, 110.4f };
        // CHIMRA sieving: wrist / turret orientations from the ready pose (GAME sequence; ground and body clear)
        static readonly float[][] PoseSieve = { new float[] { 0, 0, 0, 90, 90 }, new float[] { 0, 0, 0, 90, -90 }, new float[] { 0, 0, 0, 30, 175 }, new float[] { 0, 0, 0, 120, -175 } };
        // joint groups moved one after the other (off the target the elbow lifts first)
        protected static readonly int[][] AllTogether = { new[] { AZ, EL, EB, WR, TU } };
        static readonly int[][] OffTarget = { new[] { EB }, new[] { EL }, new[] { AZ, WR, TU } };
        static readonly int[][] OffCheMin = { new[] { EL }, new[] { WR, TU }, new[] { EB }, new[] { AZ } };
        // ARM_OPS: named poses, placements and joint orders
        readonly Dictionary<string, float[]> armPoses = new Dictionary<string, float[]>();
        protected readonly Dictionary<string, Placement> armPlaces = new Dictionary<string, Placement>();
        readonly Dictionary<string, int[][]> armOrders = new Dictionary<string, int[][]>();
        // Extension hooks for a rover that adds its own arm ops (MSLPerseverance.ModulePerseveranceRig): read the rest of
        // the ARM_OPS node, set its own buttons, clean up when an op ends, and hide base ops it replaces.
        protected virtual void LoadArmOpsExtra(ConfigNode n) { }
        protected virtual void UpdateArmUIExtra(bool arm) { }
        protected virtual void EndArmOpExtra() { }
        protected virtual bool HideArmOp(string e) { return false; }

        [KSPField(guiActive = true, guiActiveEditor = false, groupName = "arm", groupDisplayName = "#MSL_Curiosity_UI_grp_Arm", groupStartCollapsed = true, guiName = "#MSL_Curiosity_UI_Arm_task")] public string armTask = "";
        [KSPField] public float armTolerance = 1.5f;      // deg: joint at its target
        [KSPField] public float armMoveSlack = 8f;        // s on top of the travel time before a move counts as blocked
        [KSPField] public float descentSpeed = 1.5f;      // cm/s [GAME]
        [KSPField] public float descentMax = 30f;         // cm below the approach pose without contact: no target there
        [KSPField] public float mahliStandoff = .05f;     // m, model scale (MAHLI close-up standoff)
        [KSPField] public float apxsStandoff = -1f;       // m, model scale: < 0 contact (APXS); a hovering instrument stands off
        // turret tool names of the close-up imager and the contact spectrometer, and their button labels (ARM_OPS)
        protected string mahliTool = "MAHLI", apxsTool = "APXS";
        [KSPField] public float apxsTime = 20f, brushTime = 10f, sieveDwell = 2f, deliverDwell = 3f;   // s [GAME]
        [KSPField] public bool armAutoScience = true;     // MAHLI / APXS run themselves at their step
        protected IEnumerator armOp;
        string armOpName;
        protected string armFail;
        public bool ArmBusy { get { return armOp != null; } }
        // what the sampling bay is doing, null while it rests (or the rover has none)
        public virtual string BayStation { get { return null; } }

        float ArmField(int j) { switch (j) { case AZ: return shoulderAz; case EL: return shoulderEl; case EB: return elbow; case WR: return wrist; default: return turret; } }
        void SetArmField(int j, float v)
        {
            Link l; if (byName.TryGetValue(armJoints[j], out l)) v = Mathf.Clamp(v, l.lo, l.hi);
            switch (j) { case AZ: shoulderAz = v; break; case EL: shoulderEl = v; break; case EB: elbow = v; break; case WR: wrist = v; break; default: turret = v; break; }
        }
        protected Link ArmLink(int j) { Link l; return byName.TryGetValue(armJoints[j], out l) ? l : null; }
        // hold every arm joint where it is now
        void FreezeArm() { for (int j = 0; j < 5; j++) { Link l = ArmLink(j); if (l != null) SetArmField(j, l.angle); } }
        void ResetArmRates() { foreach (Link l in links) l.rateScale = 1f; }

        protected bool StartArmOp(string name, IEnumerator op)
        {
            if (!running || armOp != null || ArmLink(TU) == null) return false;
            if (vessel.srfSpeed > .05) { ScreenMessages.PostScreenMessage(MSL.Localization.Text.Get("#MSL_Curiosity_UI_arm_need_still"), 5f); return false; }
            armOpName = name; armFail = null; armOp = op; return true;
        }
        void ArmOps()
        {
            if (armOp == null) { armTask = MSL.Localization.Text.Get("#MSL_Curiosity_UI_arm_idle"); return; }
            bool more;
            try { more = armOp.MoveNext(); }
            catch (System.Exception e) { Debug.LogException(e); armFail = "#MSL_Curiosity_UI_arm_blocked"; more = false; }
            if (more) return;
            string done = armFail == null ? KSP.Localization.Localizer.Format("#MSL_Curiosity_UI_arm_done", armOpName) : MSL.Localization.Text.Get(armFail);
            if (armFail != null) FreezeArm();
            ScreenMessages.PostScreenMessage(done, 5f);
            EndArmOp();
        }
        void EndArmOp() { armOp = null; drillT = -1f; drillAnim = DRILL_OFF; EndArmOpExtra(); ResetArmRates(); }

        // Move to a pose, one joint group after the other; joints of a group are strictly rate-scaled by their share of
        // the group's max travel so they stay on the planned line and arrive together, with smooth ramp-in / ramp-out.
        // The ground stopping the turret, or a joint not there in time, aborts.
        protected IEnumerator Move(float[] pose, int[][] order, string where)
        {
            return MoveSegment(pose, order, 1f, true, true, armTolerance, where);
        }
        IEnumerator MoveSegment(float[] pose, int[][] order, float speedScale, bool easeIn, bool easeOut, float passTol, string where)
        {
            armTask = KSP.Localization.Localizer.Format("#MSL_Curiosity_UI_step_move", MSL.Localization.Text.Get(where));
            float[] start = new float[5], ratio = new float[5];
            foreach (int[] g in order)
            {
                float max = 0;
                foreach (int j in g)
                {
                    Link l = ArmLink(j); if (l == null) continue;
                    start[j] = l.angle;
                    float tgt = Mathf.Clamp(pose[j], l.lo, l.hi);
                    max = Mathf.Max(max, Mathf.Abs(tgt - start[j]));
                }
                if (max <= passTol)
                {
                    // already within tolerance: no wait, but the servos still take this pose as their target
                    foreach (int j in g) if (ArmLink(j) != null) SetArmField(j, pose[j]);
                    continue;
                }
                foreach (int j in g)
                {
                    Link l = ArmLink(j); if (l == null) continue;
                    float tgt = Mathf.Clamp(pose[j], l.lo, l.hi);
                    ratio[j] = Mathf.Abs(tgt - start[j]) / max;
                    SetArmField(j, pose[j]);
                }
                float effSpeed = Mathf.Max(.15f, speedScale);
                float limit = max / (jointRate * effSpeed * .55f) + armMoveSlack;
                float tol = easeOut ? armTolerance : passTol;
                for (float t = 0; ; t += Time.fixedDeltaTime)
                {
                    float rem = 0; bool there = true;
                    foreach (int j in g)
                    {
                        Link l = ArmLink(j); if (l == null) continue;
                        float d = Mathf.Abs(l.angle - ArmField(j));
                        if (d > rem) rem = d;
                        if (d > tol) there = false;
                    }
                    if (there) break;
                    if (t > limit || armBlockedT > .5f) { ResetArmRates(); armFail = "#MSL_Curiosity_UI_arm_blocked"; yield break; }
                    float u = Mathf.Clamp01(1f - rem / max);
                    float env = 1f;
                    if (easeIn && u < .15f) env = Mathf.Min(env, Mathf.Lerp(.25f, 1f, u / .15f));
                    if (easeOut && u > .80f) env = Mathf.Min(env, Mathf.Lerp(1f, .25f, (u - .80f) / .20f));
                    float s = env * effSpeed;
                    foreach (int j in g)
                    {
                        Link l = ArmLink(j); if (l == null) continue;
                        l.rateScale = ratio[j] > 1e-4f ? Mathf.Max(.002f, ratio[j] * s) : s;
                    }
                    yield return null;
                }
            }
            if (easeOut) ResetArmRates();
        }
        // Continuous multi-waypoint path: all 5 joints move smoothly through intermediate waypoints without stopping,
        // easing in at the start and easing out at the final pose.
        protected IEnumerator MovePath(float[][] poses, float[] speeds, string where)
        {
            if (poses == null || poses.Length == 0) yield break;
            for (int i = 0; i < poses.Length; i++)
            {
                if (poses[i] == null) continue;
                bool first = i == 0, last = i == poses.Length - 1;
                float sp = speeds != null && i < speeds.Length ? speeds[i] : 1f;
                IEnumerator m = MoveSegment(poses[i], AllTogether, sp, first, last, last ? armTolerance : armTolerance * 1.25f, where);
                while (m.MoveNext()) yield return null;
                if (armFail != null) { ResetArmRates(); yield break; }
            }
            ResetArmRates();
        }
        protected IEnumerator Dwell(float seconds, string key)
        {
            for (float t = 0; t < seconds; t += Time.fixedDeltaTime) { armTask = KSP.Localization.Localizer.Format(key, Mathf.CeilToInt(seconds - t)); yield return null; }
        }
        // Straight down at fixed tool pitch until the ground stops the turret (standoff < 0) or the turret-to-ground gap
        // is the standoff (model m).
        IEnumerator Descend(Placement p, float standoff, string tool)
        {
            float scale = Mathf.Max(.01f, part.rescaleFactor), down = 0;
            float[] start = { ArmField(EL), ArmField(EB), ArmField(WR) };
            while (true)
            {
                armTask = KSP.Localization.Localizer.Format("#MSL_Curiosity_UI_step_descend", tool, down.ToString("F1"));
                if (armBlocked) break;
                if (standoff >= 0) { float c = TurretClearance(); if (c >= 0 && c <= standoff * scale) break; }
                if (vessel.srfSpeed > .05) { armFail = "#MSL_Curiosity_UI_arm_need_still"; yield break; }
                if (down >= descentMax) { armFail = "#MSL_Curiosity_UI_arm_no_ground"; yield break; }
                float lag = 0;
                for (int j = EL; j <= WR; j++) { Link l = ArmLink(j); if (l != null) lag = Mathf.Max(lag, Mathf.Abs(l.angle - ArmField(j))); }
                if (lag < armTolerance)
                {
                    down = Mathf.Min(descentMax, down + descentSpeed * Time.fixedDeltaTime);
                    for (int j = EL; j <= WR; j++) SetArmField(j, start[j - EL] + p.perCm[j - EL] * down / scale);
                }
                yield return null;
            }
            FreezeArm();
            for (int i = 0; i < 25; i++) yield return null;   // settle on the target
        }
        protected virtual IEnumerator ReadyFromOwnPose() { return null; }
        protected IEnumerator GoReady()
        {
            if (AtPose(PoseReady)) yield break;
            Link eb = ArmLink(EB), az = ArmLink(AZ), el = ArmLink(EL);
            IEnumerator m;
            // from the stow (shoulder turned toward the body and elbow folded) smoothly up through the waypoint
            if (az != null && Mathf.Abs(az.angle - PoseStow[AZ]) < 45f && (eb == null || Mathf.Abs(eb.angle - PoseStow[EB]) < 35f))
            {
                m = MovePath(new[] { PoseStowVia, PoseReady }, null, "#MSL_Curiosity_UI_pose_ready");
                while (m.MoveNext()) yield return null; yield break;
            }
            // a rover-specific way back from one of its own poses (null: none applies)
            m = ReadyFromOwnPose();
            if (m != null) { while (m.MoveNext()) yield return null; yield break; }
            // shoulder still turned toward the body but the elbow not folded (e.g. a stow aborted midway): through the
            // waypoint first, so the upper arm clears the body's front
            if (az != null && Mathf.Abs(az.angle - PoseStow[AZ]) < 45f)
            {
                m = Move(PoseStowVia, AllTogether, "#MSL_Curiosity_UI_pose_ready"); while (m.MoveNext()) yield return null; if (armFail != null) yield break;
            }
            // elbow-up placement family: lift the elbow off the target first (the elbow sign depends on the rover)
            m = Move(PoseReady, eb != null && Mathf.Abs(eb.angle) > 100f ? OffTarget : AllTogether, "#MSL_Curiosity_UI_pose_ready");
            while (m.MoveNext()) yield return null;
        }
        bool AtPose(float[] pose) { for (int j = 0; j < 5; j++) { Link l = ArmLink(j); if (l != null && Mathf.Abs(l.angle - Mathf.Clamp(pose[j], l.lo, l.hi)) > armTolerance) return false; } return true; }
        protected float PoseDist(float[] pose) { float d = 0f; for (int j = 0; j < 5; j++) { Link l = ArmLink(j); if (l != null) d += Mathf.Abs(l.angle - Mathf.Clamp(pose[j], l.lo, l.hi)); } return d; }
        protected void RunExperiment(string id)
        {
            if (!armAutoScience) return;
            foreach (ModuleCuriosityExperiment m in vessel.FindPartModulesImplementing<ModuleCuriosityExperiment>())
                if (m.experimentID == id)
                {
                    if (m.GetData().Length == 0) m.DeployExperiment();
                    else ScreenMessages.PostScreenMessage(MSL.Localization.Text.Get("#MSL_Curiosity_UI_arm_has_data"), 5f);
                    return;
                }
        }

        IEnumerator OpStow()
        {
            IEnumerator m = GoReady(); while (m.MoveNext()) yield return null; if (armFail != null) yield break;
            m = MovePath(new[] { PoseStowVia, PoseStow }, null, "#MSL_Curiosity_UI_pose_stow"); while (m.MoveNext()) yield return null;
        }
        IEnumerator OpUnstow() { IEnumerator m = GoReady(); while (m.MoveNext()) yield return null; }
        // ready -> approach (-> survey) -> descend -> work -> back to the approach pose -> ready
        protected IEnumerator Placed(Placement p, float standoff, string tool, IEnumerator work, IEnumerator survey = null)
        {
            IEnumerator m = GoReady(); while (m.MoveNext()) yield return null; if (armFail != null) yield break;
            m = Move(p.pose, AllTogether, "#MSL_Curiosity_UI_pose_target"); while (m.MoveNext()) yield return null; if (armFail != null) yield break;
            if (survey != null) while (survey.MoveNext()) yield return null;
            m = Descend(p, standoff, tool); while (m.MoveNext()) yield return null;
            if (armFail == null) while (work.MoveNext()) yield return null;
            string failed = armFail; armFail = null;
            m = Move(p.pose, AllTogether, "#MSL_Curiosity_UI_pose_target"); while (m.MoveNext()) yield return null;
            if (armFail == null) { m = Move(PoseReady, Order("place_back", OffTarget), "#MSL_Curiosity_UI_pose_ready"); while (m.MoveNext()) yield return null; }
            if (failed != null) armFail = failed;
        }
        IEnumerator MahliWork()
        {
            RunExperiment("MSL_MAHLI");
            IEnumerator m = Dwell(3f, "#MSL_Curiosity_UI_step_closeup"); while (m.MoveNext()) yield return null;
        }
        protected IEnumerator ApxsWork()
        {
            IEnumerator m = Dwell(apxsTime, "#MSL_Curiosity_UI_step_apxs");
            while (m.MoveNext()) { if (!ArmPlaced) { armFail = "#MSL_Curiosity_UI_arm_lost"; yield break; } yield return null; }
            RunExperiment("MSL_APXS");
        }
        IEnumerator BrushWork()
        {
            IEnumerator m = Dwell(brushTime, "#MSL_Curiosity_UI_step_brush");
            drillT = 0f;   // the DRT motor sound
            while (m.MoveNext()) yield return null;
            drillT = -1f;
        }
        // drilled biome, delivered to the inlets at the end of the campaign
        string drilledBody, drilledBiome;
        IEnumerator DrillWork()
        {
            drillT = 0f; drillAnim = DRILL_RUN;
            while (drillT < drillTime)
            {
                double need = drillECs * Time.fixedDeltaTime;
                if (!ArmPlaced || vessel.srfSpeed > .1 || part.RequestResource("ElectricCharge", need) < need * .95) { drillT = -1f; armFail = "#MSL_Curiosity_UI_drill_lost"; drillAnim = DRILL_OFF; yield break; }
                drillT += Time.fixedDeltaTime;
                armTask = KSP.Localization.Localizer.Format("#MSL_Curiosity_UI_drilling", Mathf.CeilToInt(drillTime - drillT));
                yield return null;
            }
            drillT = -1f; drillAnim = DRILL_OFF; drilledBody = vessel.mainBody.name; drilledBiome = Biome(vessel);
        }
        // ArmPlaced is within reach only (armContactRange, any tool): from there the bit would run in the air
        bool DrillPlaced
        {
            get
            {
                float c = TurretClearance();
                return drillFeed != null && c >= 0f && c < .01f * part.rescaleFactor && Vector3.Dot(drillFeed.forward, (Vector3)vessel.upAxis) > .9f;
            }
        }
        IEnumerator OpDrill()
        {
            drilledBody = null;
            IEnumerator m;
            // the drill already standing on the ground (placed by hand): drill there
            if (DrillPlaced)
            {
                m = DrillWork(); while (m.MoveNext()) yield return null; if (armFail != null) yield break;
                m = Move(PoseReady, OffTarget, "#MSL_Curiosity_UI_pose_ready"); while (m.MoveNext()) yield return null;   // elbow first: off the surface before the rest swings
            }
            else { m = Placed(PlaceDrill, -1f, "Drill", DrillWork()); while (m.MoveNext()) yield return null; }
            if (armFail != null || drilledBody == null) yield break;
            for (int k = 0; k < PoseSieve.Length; k++)
            {
                m = Move(PoseSieve[k], AllTogether, "#MSL_Curiosity_UI_pose_sieve"); while (m.MoveNext()) yield return null; if (armFail != null) yield break;
                m = Dwell(sieveDwell, "#MSL_Curiosity_UI_step_sieve"); drillT = 0f; drillAnim = DRILL_HAMMER; while (m.MoveNext()) yield return null; drillT = -1f; drillAnim = DRILL_OFF;
            }
            m = Move(PoseReady, AllTogether, "#MSL_Curiosity_UI_pose_ready"); while (m.MoveNext()) yield return null; if (armFail != null) yield break;
            m = Move(PoseCheMin, AllTogether, "#MSL_Curiosity_UI_pose_chemin"); while (m.MoveNext()) yield return null; if (armFail != null) yield break;
            m = Dwell(deliverDwell, "#MSL_Curiosity_UI_step_deliver_chemin"); while (m.MoveNext()) yield return null;
            m = Move(PoseReady, OffCheMin, "#MSL_Curiosity_UI_pose_ready"); while (m.MoveNext()) yield return null; if (armFail != null) yield break;
            m = Move(PoseSam, AllTogether, "#MSL_Curiosity_UI_pose_sam"); while (m.MoveNext()) yield return null; if (armFail != null) yield break;
            m = Dwell(deliverDwell, "#MSL_Curiosity_UI_step_deliver_sam"); while (m.MoveNext()) yield return null;
            sampleBody = drilledBody; sampleBiome = drilledBiome;
            ScreenMessages.PostScreenMessage(KSP.Localization.Localizer.Format("#MSL_Curiosity_UI_drill_done", sampleBiome), 5f);
            m = Move(PoseReady, AllTogether, "#MSL_Curiosity_UI_pose_ready"); while (m.MoveNext()) yield return null;
        }

        [KSPEvent(guiActive = true, guiName = "#MSL_Curiosity_UI_Arm_unstow", groupName = "arm", groupDisplayName = "#MSL_Curiosity_UI_grp_Arm", groupStartCollapsed = true)]
        public void ArmUnstow() { StartArmOp(MSL.Localization.Text.Get("#MSL_Curiosity_UI_Arm_unstow"), OpUnstow()); }
        [KSPEvent(guiActive = true, guiName = "#MSL_Curiosity_UI_Arm_stow", groupName = "arm", groupDisplayName = "#MSL_Curiosity_UI_grp_Arm", groupStartCollapsed = true)]
        public void ArmStow() { StartArmOp(MSL.Localization.Text.Get("#MSL_Curiosity_UI_Arm_stow"), OpStow()); }
        [KSPEvent(guiActive = true, guiName = "#MSL_Curiosity_UI_Arm_mahli", groupName = "arm", groupDisplayName = "#MSL_Curiosity_UI_grp_Arm", groupStartCollapsed = true)]
        public void ArmMahli() { StartArmOp(Events["ArmMahli"].guiName, Placed(PlaceMahli, mahliStandoff, mahliTool, MahliWork(), Dwell(3f, "#MSL_Curiosity_UI_step_survey"))); }
        [KSPEvent(guiActive = true, guiName = "#MSL_Curiosity_UI_Arm_apxs", groupName = "arm", groupDisplayName = "#MSL_Curiosity_UI_grp_Arm", groupStartCollapsed = true)]
        public void ArmApxs() { StartArmOp(Events["ArmApxs"].guiName, Placed(PlaceApxs, apxsStandoff, apxsTool, ApxsWork())); }
        [KSPEvent(guiActive = true, guiName = "#MSL_Curiosity_UI_Arm_drt", groupName = "arm", groupDisplayName = "#MSL_Curiosity_UI_grp_Arm", groupStartCollapsed = true)]
        public void ArmDrt() { StartArmOp(MSL.Localization.Text.Get("#MSL_Curiosity_UI_Arm_drt"), Placed(PlaceDrt, -1f, "DRT", BrushWork())); }
        [KSPEvent(guiActive = true, guiName = "#MSL_Curiosity_UI_Drill_sample", groupName = "arm", groupDisplayName = "#MSL_Curiosity_UI_grp_Arm", groupStartCollapsed = true)]
        public void DrillSample() { StartArmOp(MSL.Localization.Text.Get("#MSL_Curiosity_UI_Drill_sample"), OpDrill()); }
        [KSPEvent(guiActive = true, guiName = "#MSL_Curiosity_UI_Arm_abort", groupName = "arm", groupDisplayName = "#MSL_Curiosity_UI_grp_Arm", groupStartCollapsed = true)]
        public void ArmAbort() { if (armOp == null) return; EndArmOp(); FreezeArm(); ScreenMessages.PostScreenMessage(MSL.Localization.Text.Get("#MSL_Curiosity_UI_arm_aborted"), 5f); }
        static readonly string[] armOpEvents = { "ArmUnstow", "ArmStow", "ArmMahli", "ArmApxs", "ArmDrt", "DrillSample" };
        void UpdateArmUI()
        {
            bool arm = running && byName.ContainsKey("Arm_Turret");
            foreach (string e in armOpEvents) Events[e].guiActive = arm && armOp == null && !HideArmOp(e);
            UpdateArmUIExtra(arm);
            Events["ArmAbort"].guiActive = arm && armOp != null;
            Fields["armTask"].guiActive = arm && armOp != null;   // idle: the buttons say it
        }

        // ---- turret contact geometry: a core sphere plus one sphere on each tool's contact point (the box hull made placed
        // tools hover). Turret frame (x, y, z) of the model is (x, z, y) in Unity; model metres.
        Vector3 turretCore = new Vector3(0, .155f, 0);
        float turretCoreR = .2f, turretToolR = .04f;
        Vector3[] turretTools = { U(0, -.25f, .149f), U(.192f, .159f, .174f), U(-.207f, .125f, .178f), U(-.272f, -.098f, .192f), U(.268f, -.090f, .145f) };
        static Vector3 U(float x, float y, float z) { return new Vector3(x, z, y); }

        // ARM_OPS node of the rig MODULE. Poses are hinge degrees in armJoints order; contact points are turret-local
        // Unity, model m. What the node leaves out keeps the defaults above.
        //   POSE { name = ready | stow | stowVia | <op pose>   pose = az, el, elbow, wrist, turret }
        //   PLACE { name = mahli | apxs | drt | drill | <tool>   pose = ...   perCm = el, elbow, wrist }
        //   ORDER { name = <pose> (ready to it) | <pose>_back   group = 0, 1   group = 2, 3, 4 }
        //   CONTACT { core = x, y, z   coreRadius = r   toolRadius = r   tool = x, y, z ... }
        void LoadArmOps(ConfigNode n)
        {
            if (n == null) return;
            // a node missing a value is skipped (with a log line), so the defaults stay
            foreach (ConfigNode p in n.GetNodes("POSE"))
            {
                string nm = p.GetValue("name"), v = p.GetValue("pose");
                if (string.IsNullOrEmpty(nm) || string.IsNullOrEmpty(v)) { Debug.LogWarning("[MSL] ARM_OPS POSE without name or pose skipped"); continue; }
                float[] pose = CfgFloats(v, armJoints.Length, "POSE " + nm + " pose"); if (pose == null) continue;
                armPoses[nm] = pose;
            }
            foreach (ConfigNode p in n.GetNodes("PLACE"))
            {
                string nm = p.GetValue("name"), v = p.GetValue("pose"), pc = p.GetValue("perCm");
                if (string.IsNullOrEmpty(nm) || string.IsNullOrEmpty(v) || string.IsNullOrEmpty(pc)) { Debug.LogWarning("[MSL] ARM_OPS PLACE " + nm + " without name, pose or perCm skipped"); continue; }
                float[] pose = CfgFloats(v, armJoints.Length, "PLACE " + nm + " pose"), perCm = CfgFloats(pc, WR - EL + 1, "PLACE " + nm + " perCm");
                if (pose == null || perCm == null) continue;
                armPlaces[nm] = new Placement(pose, perCm);
            }
            foreach (ConfigNode o in n.GetNodes("ORDER"))
            {
                if (string.IsNullOrEmpty(o.GetValue("name"))) { Debug.LogWarning("[MSL] ARM_OPS ORDER without name skipped"); continue; }
                List<int[]> g = new List<int[]>(); bool ok = true;
                foreach (string v in o.GetValues("group"))
                {
                    float[] f = CfgFloats(v, -1, "ORDER " + o.GetValue("name") + " group"); if (f == null) { ok = false; break; }
                    int[] j = new int[f.Length];
                    for (int i = 0; i < f.Length && ok; i++)
                    {
                        j[i] = (int)f[i];
                        if (j[i] < 0 || j[i] >= armJoints.Length || j[i] != f[i]) { Debug.LogWarning("[MSL] ARM_OPS ORDER " + o.GetValue("name") + ": joint " + v + " not 0-" + (armJoints.Length - 1) + ", skipped"); ok = false; }
                    }
                    g.Add(j);
                }
                if (ok && g.Count > 0) armOrders[o.GetValue("name")] = g.ToArray();
                else if (ok) Debug.LogWarning("[MSL] ARM_OPS ORDER " + o.GetValue("name") + " without group skipped");
            }
            float[] q; Placement pl;
            if (armPoses.TryGetValue("ready", out q)) PoseReady = q;
            if (armPoses.TryGetValue("stow", out q)) PoseStow = q;
            if (armPoses.TryGetValue("stowVia", out q)) PoseStowVia = q;
            if (armPlaces.TryGetValue("mahli", out pl)) PlaceMahli = pl;
            if (armPlaces.TryGetValue("apxs", out pl)) PlaceApxs = pl;
            if (armPlaces.TryGetValue("drt", out pl)) PlaceDrt = pl;
            if (armPlaces.TryGetValue("drill", out pl)) PlaceDrill = pl;
            ConfigNode c = n.GetNode("CONTACT");
            if (c != null)
            {
                // all or nothing: a CONTACT missing a value or with a bad one keeps the defaults
                float[] core = CfgFloats(c.GetValue("core"), 3, "CONTACT core"), cr = CfgFloats(c.GetValue("coreRadius"), 1, "CONTACT coreRadius"),
                    tr = CfgFloats(c.GetValue("toolRadius"), 1, "CONTACT toolRadius");
                List<Vector3> t = new List<Vector3>(); bool ok = core != null && cr != null && tr != null;
                foreach (string v in c.GetValues("tool")) { float[] f = CfgFloats(v, 3, "CONTACT tool"); if (f == null) ok = false; else t.Add(new Vector3(f[0], f[1], f[2])); }
                if (ok) { turretCore = new Vector3(core[0], core[1], core[2]); turretCoreR = cr[0]; turretToolR = tr[0]; turretTools = t.ToArray(); }
                else Debug.LogWarning("[MSL] ARM_OPS CONTACT incomplete, default contact points kept");
            }
            n.TryGetValue("mahliTool", ref mahliTool); n.TryGetValue("apxsTool", ref apxsTool);
            string e = null;
            if (n.TryGetValue("mahliEvent", ref e)) Events["ArmMahli"].guiName = MSL.Localization.Text.Get(e);
            e = null; if (n.TryGetValue("apxsEvent", ref e)) Events["ArmApxs"].guiName = MSL.Localization.Text.Get(e);
            LoadArmOpsExtra(n);
        }
        // count values (-1: any number, at least one), or null with a log line: a bad ARM_OPS value never stops OnStart
        static float[] CfgFloats(string s, int count, string what)
        {
            if (string.IsNullOrEmpty(s)) { Debug.LogWarning("[MSL] ARM_OPS " + what + " missing, skipped"); return null; }
            float[] f;
            try { f = Floats(s); } catch (System.FormatException) { Debug.LogWarning("[MSL] ARM_OPS " + what + " = " + s + " not numbers, skipped"); return null; }
            if (count >= 0 ? f.Length != count : f.Length == 0) { Debug.LogWarning("[MSL] ARM_OPS " + what + " = " + s + ": " + f.Length + " values, want " + (count >= 0 ? count.ToString() : "some") + ", skipped"); return null; }
            return f;
        }
        protected static float[] Floats(string s) { string[] a = s.Split(','); float[] f = new float[a.Length]; for (int i = 0; i < a.Length; i++) f[i] = MSL.Modules.Number(a[i].Trim()); return f; }
        protected float[] ArmPose(string name) { float[] p; return armPoses.TryGetValue(name, out p) ? p : null; }
        protected int[][] Order(string name, int[][] fallback) { int[][] o; return armOrders.TryGetValue(name, out o) ? o : fallback; }
    }
}
