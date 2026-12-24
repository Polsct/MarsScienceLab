// ModulePerseveranceRig: the Curiosity rig (ModuleCuriosityRig) with Perseverance sampling. The sample handling arm
// (ModuleSampleHandling, on the ACA part in the belly) is a part on the rover and the bit carousel (ModuleBitCarousel)
// sits on the rover body itself; an op that needs one the rover lacks does not start:
//   core       the SHA puts an empty tube into a coring bit in the bit carousel through its lower door (released
//              once, the first time); the carousel rotor turns that bit to its upper door, the arm docks and takes the
//              bit, places the drill and cores (rotary-percussive), shows the full bit to Mastcam-Z, docks again and puts
//              the bit back; the SHA takes the tube out, measures, seals and stores it
//   abrade     the arm takes an abrading bit, grinds a patch, blows it clean with the gas dust removal tool (gDRT),
//              images it with WATSON, maps it with SHERLOC and PIXL, then puts the abrading bit back
// The nine bits are in the carousel and a launch bit is in the chuck: before its first exchange the arm, at ready, lets the
// launch bit go and it falls to the ground. The sample tube is inside the hollow coring
// bit: the SHA put it there, the corer drills with bit and tube and hands both back. Each exchange is a dock of its own:
// the corer comes in along the carousel's ring axis to a teach point (the stabilizers through the ring), then slowly until
// its four posts sit in the four docking cones (the ring turns on its bearing until the cones sit under them) and is held
// there; the spindle turns its drive socket to the bit's drive tangs, the chuck opens, feeds forward over the bit in the
// holder at the upper door, closes on it and feeds back with it (or the spindle turns the bit to its holder's cam rollers,
// the chuck feeds it into the empty holder, lets go and feeds back); then out the same way.
//   drop-off   the SHA takes a sealed tube out of storage and the sealing station pushes it out of the belly; the arm
//              then looks under the rover with WATSON to see whether the tube lies or stands
// Each move between two poses follows the joint order planned for it (ORDER), else all joints together.
// Times are GAME.
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using MSLCuriosity;

[assembly: KSPAssembly("MSLPerseverance", 1, 1)]
[assembly: KSPAssemblyDependency("MSLCuriosity", 1, 1)]

namespace MSLPerseverance
{
    public class ModulePerseveranceRig : ModuleCuriosityRig
    {
        [KSPField] public float coreTime = 60f, abradeTime = 40f, coreECs = .2f;   // s, s, EC/s [GAME]
        [KSPField] public float presentDwell = 5f, puffTime = 3f, sherlocTime = 15f, watsonDwell = 3f, cacheDwell = 4f;   // s [GAME]
        [KSPField] public float sherlocStandoff = .048f, gdrtStandoff = .03f;   // m, model scale
        [KSPField] public float corerStroke = .05f, abradeStroke = .008f;       // m, model: bit travel past rest while working
        [KSPField] public float corerRpm = 100f;          // (estimated)
        [KSPField(isPersistant = true)] public bool launchBit = true;   // the launch bit still in the chuck
        [KSPField] public float bitFeedRate = .03f;       // m/s, model: the corer's feed in a bit exchange [GAME]
        [KSPField] public float indexRpm = 15f;           // the spindle turning to a bit's drive tangs [GAME]
        [KSPField] public float chuckTime = 1.5f;         // s: the chuck opening or closing [GAME]
        [KSPField] public float preloadTime = 2f;         // s: the posts held down in the cones before the exchange [GAME]
        [KSPField] public float slideSpeed = .65f;        // joint rate fraction from the dock standoff to the teach point
        [KSPField] public float dockSpeed = .35f;         // joint rate fraction between the teach point and the seat
        // the drive socket's meshes (children of the turret named corerPrefix*), turned about corerAxis through corerPivot
        // (turret-local Unity, model m) and fed along it
        // corerSpindle: the chuck's meshes, which only feed with it; corerBody: the motors' and front sleeve's, which feed
        // with it up to corerBodyFeed (then the chuck runs on out of the sleeve on its shaft); launchBit: the launch bit's
        // meshes among the socket's (they turn and feed with it).
        // corerChuck: where the chuck holds a bit's drive end (turret-local Unity, model m); corerFeed: the chuck's feed;
        // corerReach: the drill contact along corerAxis (the bit's tip is fed up to it before it works).
        string corerPrefix;
        string[] feedPrefix = new string[0], bodyPrefix = new string[0], launchPrefix = new string[0];
        float corerBodyFeed = .04f, corerReach = -1f;
        Vector3 corerPivot, corerAxis = Vector3.right, corerChuck;
        float corerFeedMax = .13f;
        Vector2 presentMast = new Vector2(float.NaN, float.NaN);   // Mastcam-Z yaw, pitch (deg, + left / + up) at "present"
        Vector2 mastHome; bool mastAimed;                          // the mast's own az / el while Present aims it
        class CorerMesh { public Transform t; public Vector3 pos0; public Quaternion rot0; public Renderer[] r; public bool launch; }
        readonly List<CorerMesh> corer = new List<CorerMesh>();
        readonly List<CorerMesh> feedMeshes = new List<CorerMesh>(), bodyMeshes = new List<CorerMesh>();
        Transform turretT;
        float exFeed;                              // m, model: the corer fed forward for a bit exchange
        Vector3 launchDrop;                        // turret-local offset of the falling launch bit
        bool launchLetGo;                          // the chuck has let the launch bit go (it is falling)
        // the carousel bit in the chuck: its frame (a child of the turret while held), pose at no feed and no spin, slot
        Transform heldBit; Vector3 heldPos; Quaternion heldRot; int heldSlot = -1;
        bool exchanging;                           // the chuck is working on a bit in the carousel (exFeed is the op's)
        // DOCK_SLIDE: close poses of the straight move in along the carousel ring axis, standoff -> teach -> seated
        float[][] dockSlide; int dockTeachIdx = -1;
        const int CORER_OFF = 0, CORER_CORE = 1, CORER_ABRADE = 2;
        int corerMode; float corerWork = 1f, corerFeed, corerSpin, corerAngle;

        protected override void LoadArmOpsExtra(ConfigNode n)
        {
            corerPrefix = n.GetValue("corer");
            if (n.HasValue("corerPivot")) corerPivot = MSL.Modules.Vec(n.GetValue("corerPivot"));
            if (n.HasValue("corerAxis")) corerAxis = MSL.Modules.Vec(n.GetValue("corerAxis")).normalized;
            corerChuck = n.HasValue("corerChuck") ? MSL.Modules.Vec(n.GetValue("corerChuck")) : corerPivot;
            if (n.HasValue("corerFeed")) corerFeedMax = MSL.Modules.Number(n.GetValue("corerFeed"));
            if (n.HasValue("corerSpindle")) feedPrefix = Names(n.GetValue("corerSpindle"));
            if (n.HasValue("corerBody")) bodyPrefix = Names(n.GetValue("corerBody"));
            if (n.HasValue("launchBit")) launchPrefix = Names(n.GetValue("launchBit"));
            if (n.HasValue("corerBodyFeed")) corerBodyFeed = MSL.Modules.Number(n.GetValue("corerBodyFeed"));
            if (n.HasValue("corerReach")) corerReach = MSL.Modules.Number(n.GetValue("corerReach"));
            if (n.HasValue("presentMast")) { float[] m = Floats(n.GetValue("presentMast")); presentMast = new Vector2(m[0], m[1]); }
            ConfigNode ds = n.GetNode("DOCK_SLIDE");
            if (ds != null)
            {
                List<float[]> pts = new List<float[]>();
                foreach (string v in ds.GetValues("pose")) pts.Add(Floats(v));
                dockTeachIdx = ds.HasValue("teach") ? (int)MSL.Modules.Number(ds.GetValue("teach")) : -1;
                if (dockTeachIdx > 0 && dockTeachIdx < pts.Count - 1) dockSlide = pts.ToArray();
            }
        }
        protected override void FindDrillExtra()
        {
            Transform tu = body == null || string.IsNullOrEmpty(corerPrefix) ? null : MSL.Modules.Find(body, "Arm_Turret");
            shaRef.Reset(); bcRef.Reset();
            if (tu == turretT) return;
            corer.Clear(); feedMeshes.Clear(); bodyMeshes.Clear(); heldBit = null; heldSlot = -1;
            turretT = tu;
            if (tu == null) return;
            foreach (Transform c in tu)
            {
                CorerMesh cm = new CorerMesh { t = c, pos0 = c.localPosition, rot0 = c.localRotation };
                if (c.name.StartsWith(corerPrefix)) { cm.launch = Starts(c.name, launchPrefix); if (cm.launch) cm.r = c.GetComponentsInChildren<Renderer>(true); corer.Add(cm); }
                else if (Starts(c.name, feedPrefix)) feedMeshes.Add(cm);
                else if (Starts(c.name, bodyPrefix)) bodyMeshes.Add(cm);
            }
            corerFeed = corerSpin = corerAngle = exFeed = 0f; exchanging = false; launchDrop = Vector3.zero; launchLetGo = false;
            if (HighLogic.LoadedSceneIsEditor) launchBit = true;
            ShowLaunch();
        }
        void ShowLaunch() { foreach (CorerMesh c in corer) if (c.launch && c.r != null) foreach (Renderer r in c.r) if (r != null) r.enabled = launchBit; }
        bool HasLaunchBit { get { foreach (CorerMesh c in corer) if (c.launch && c.t != null) return true; return false; } }
        // the launch bit is gone once the chuck has let it go (also when the op stops while it falls)
        void LaunchBitGone() { launchBit = false; launchLetGo = false; launchDrop = Vector3.zero; ShowLaunch(); }
        // MEDA wind sensor probe (Mast_MEDA, on its boom on the mast): folded back along the boom while the mast is
        // stowed, it swings out once the mast stands and folds back in before the mast goes down (the fold waits).
        [KSPField] public float medaRate = 3f;   // x the mast rate: the half turn in about 7 s at 9 deg/s
        float medaStow = float.NaN;              // the probe's stowed joint angle (its touchdown pose)
        float MedaStow(Link p) { if (float.IsNaN(medaStow)) medaStow = AngleOf(p, p.touchRot); return medaStow; }
        bool MastHeldUp { get { Link f = LinkNamed("Mast_Fold"); return Mathf.Abs(mastFold) < .5f && (f == null || Mathf.Abs(f.angle) < .5f); } }
        protected override void ServoExtra(Link l)
        {
            if (l.name != "Mast_MEDA") return;
            l.rateScale = medaRate;
            JointServo(l, MastHeldUp ? 0f : MedaStow(l));
        }
        protected override float MastFoldTarget()
        {
            Link p = LinkNamed("Mast_MEDA"), f = LinkNamed("Mast_Fold");
            if (p == null || f == null || Mathf.Abs(mastFold) < .5f) return mastFold;
            return Mathf.Abs(p.angle - MedaStow(p)) > .1f ? f.angle : mastFold;
        }
        static string[] Names(string list) { List<string> o = new List<string>(); foreach (string x in list.Split(',')) if (x.Trim().Length > 0) o.Add(x.Trim()); return o.ToArray(); }
        static bool Starts(string name, string[] prefixes) { foreach (string p in prefixes) if (name.StartsWith(p)) return true; return false; }
        protected override void EndArmOpExtra()
        {
            corerMode = CORER_OFF;
            ModuleSampleHandling sha = Sha;
            if (sha != null) sha.AbortProcess();
            exchanging = false;   // an aborted exchange: exFeed feeds back on its own (DrillAnimateExtra)
            if (launchLetGo) LaunchBitGone();   // stopped while it fell: it is on the ground
            if (mastAimed) { mastAz = mastHome.x; mastEl = mastHome.y; mastAimed = false; }   // aborted in Present's dwell
            ModuleBitCarousel bc = Bc;
            if (bc != null && bc.Docked) bc.Dock(false);
        }
        // The chuck holds what the carousel says the arm has: a carousel bit's frame goes on the turret, on the drill axis.
        void SyncHeldBit()
        {
            if (turretT == null) return;
            ModuleBitCarousel bc = Bc;
            int want = bc == null ? -1 : bc.BitOut;
            if (want >= 0 && launchBit && !launchLetGo) { launchBit = false; ShowLaunch(); }   // a carousel bit in the chuck (a save from before the launch bit)
            if (want == heldSlot) return;
            heldBit = null; heldSlot = -1;
            if (want < 0) return;
            Transform b = bc.BitFrame(want); if (b == null) return;
            b.SetParent(turretT, false);
            heldPos = corerChuck; heldRot = Quaternion.FromToRotation(bc.BitAxis(want), corerAxis);
            Vector3 tg = bc.BitTangs(want);         // its drive tangs in the socket's slots
            if (tg != Vector3.zero) heldRot = Quaternion.AngleAxis(-Quarter(Vector3.SignedAngle(SocketRef, heldRot * tg, corerAxis)), corerAxis) * heldRot;
            heldBit = b; heldSlot = want;
        }
        // the socket's slots stand at 45 + 90 n deg from this (turret-local, no spin): any turret axis across the drill axis
        Vector3 SocketRef { get { return Vector3.ProjectOnPlane(Mathf.Abs(corerAxis.y) < .9f ? Vector3.up : Vector3.right, corerAxis).normalized; } }
        static float Quarter(float a) { return Mathf.Repeat(a + 45f, 90f) - 45f; }   // the socket has four slots: the turn left to the nearest
        // the spindle turns by deg (the empty socket to a bit's drive tangs, or the held bit to its holder)
        IEnumerator Index(float deg, string phase)
        {
            float left = Mathf.Abs(deg), s = Mathf.Sign(deg);
            string task = Step(phase, MSL.Localization.Text.Get("#MSL_Perseverance_UI_bx_index"));
            while (left > 1e-3f)
            {
                float d = Mathf.Min(left, indexRpm * 6f * Time.fixedDeltaTime);
                corerAngle = Mathf.Repeat(corerAngle + s * d, 360f); left -= d;
                armTask = task;
                yield return null;
            }
        }
        // a turret-local pose -> the corer's own frame (no spin, no feed), the corer fed to feed
        void ToCorerFrame(Vector3 lp, Quaternion lr, float feed, out Vector3 p0, out Quaternion r0)
        {
            Quaternion ri = Quaternion.Inverse(Quaternion.AngleAxis(corerAngle, corerAxis));
            p0 = corerPivot + ri * (lp - corerAxis * (corerFeed + feed) - corerPivot); r0 = ri * lr;
        }
        // visual only: the bit spins and feeds into the rock (coring: hammering), retracts when off
        // Hotspot 13: idle frames used to rewrite every mesh's localRotation/localPosition (and run
        // Quaternion.AngleAxis) even when no pose parameter moved. The last written pose is cached
        // and the whole block is skipped while nothing changes: idle, spins and feeds decayed to
        // rest, no work or exchange running, held bit unchanged.
        float poseAngle = float.NaN;
        Vector3 poseLaunchDrop = new Vector3(float.NaN, 0f, 0f);
        float poseShift = float.NaN;
        bool poseHeld; Vector3 poseHeldPos; Quaternion poseHeldRot;
        protected override void DrillAnimateExtra()
        {
            if (corer.Count == 0) return;
            SyncHeldBit();
            float dt = Time.deltaTime; if (dt <= 0f) return;
            if (!exchanging && exFeed > 0f) exFeed = Mathf.MoveTowards(exFeed, 0f, bitFeedRate * dt);   // an aborted exchange feeds back
            bool work = corerMode != CORER_OFF && drillT >= 0f;
            // the bit's tip first feeds up to the contact (a short bit stands back from it), then into the rock
            float gap = work && corerReach > 0f && heldBit != null ? Mathf.Max(0f, corerReach - Vector3.Dot(corerChuck, corerAxis) - HeldLength) : 0f;
            float want = work ? gap * Mathf.Clamp01(drillT / corerWork / .05f) + (corerMode == CORER_CORE ? corerStroke : abradeStroke) * Mathf.Clamp01((drillT / corerWork - .05f) / .9f) : 0f;
            corerFeed = work ? want : Mathf.MoveTowards(corerFeed, 0f, drillFeedSpeed * dt);
            corerSpin = Mathf.MoveTowards(corerSpin, work ? corerRpm * 6f : 0f, corerRpm * 6f * dt);   // deg/s, 1 s spin-up
            corerAngle = Mathf.Repeat(corerAngle + corerSpin * dt, 360f);
            float hammer = work && corerMode == CORER_CORE ? drillHammer * Random.value : 0f;
            float shiftMag = corerFeed + hammer + exFeed;
            // nothing moved since the last write and nothing is running: the poses below would be
            // identical - skip them instead of dirtying the transform hierarchy every render frame
            if (!work && !exchanging && corerSpin <= 0f && shiftMag == poseShift &&
                corerAngle == poseAngle && launchDrop == poseLaunchDrop && (heldBit != null) == poseHeld &&
                (heldBit == null || heldPos == poseHeldPos && heldRot == poseHeldRot))
                return;
            poseAngle = corerAngle; poseShift = shiftMag; poseLaunchDrop = launchDrop;
            poseHeld = heldBit != null; poseHeldPos = heldPos; poseHeldRot = heldRot;
            Quaternion r = Quaternion.AngleAxis(corerAngle, corerAxis);
            Vector3 shift = corerAxis * shiftMag;
            foreach (CorerMesh c in corer) { if (c.t == null) continue; c.t.localRotation = r * c.rot0; c.t.localPosition = corerPivot + r * (c.pos0 - corerPivot) + shift + (c.launch ? launchDrop : Vector3.zero); }
            foreach (CorerMesh c in feedMeshes) if (c.t != null) c.t.localPosition = c.pos0 + shift;
            Vector3 lag = corerAxis * Mathf.Min(corerFeed + exFeed, corerBodyFeed);
            foreach (CorerMesh c in bodyMeshes) if (c.t != null) c.t.localPosition = c.pos0 + lag;
            if (heldBit != null) { heldBit.localRotation = r * heldRot; heldBit.localPosition = corerPivot + r * (heldPos - corerPivot) + shift; }
        }

        float HeldLength { get { ModuleBitCarousel bc = Bc; float l = bc == null || heldSlot < 0 ? 0f : bc.BitLength(heldSlot); return l > 0f ? l : corerReach - Vector3.Dot(corerChuck, corerAxis); } }
        // the SHA and the carousel on the rover's parts, cached (DrillAnimateExtra asks every frame)
        readonly Sibling<ModuleSampleHandling> shaRef = new Sibling<ModuleSampleHandling>();
        readonly Sibling<ModuleBitCarousel> bcRef = new Sibling<ModuleBitCarousel>();
        ModuleSampleHandling Sha { get { return shaRef.Get(part); } }
        ModuleBitCarousel Bc { get { return bcRef.Get(part); } }
        // Hotspot 15: the wait loops below ran Localizer.Format("#...step_sha", station) every
        // render frame; the text only changes when the station does, so cache it per label value.
        string stepShaStation, stepShaText;
        string StepSha(string station)
        {
            if (station != stepShaStation)
            {
                stepShaStation = station;
                stepShaText = KSP.Localization.Localizer.Format("#MSL_Perseverance_UI_step_sha", station);
            }
            return stepShaText;
        }
        public override string BayStation { get { ModuleSampleHandling sha = Sha; return sha != null && sha.Busy ? StepSha(sha.Station) : null; } }
        // started: this op started the sequence waited on (Failed is the last sequence's, which may be an older one's)
        IEnumerator WaitSha(ModuleSampleHandling sha, bool started = true)
        {
            while (sha.Busy) { armTask = StepSha(sha.Station); yield return null; }
            if (started && sha.Failed) armFail = "#MSL_Perseverance_UI_sha_failed";
        }
        // The carousel brings the wanted bit (core / abrade) to its upper door, its doors released first if still latched.
        // The rotor waits for a running SHA sequence (it may be reaching into the lower door).
        IEnumerator Carousel(ModuleBitCarousel bc, string slot)
        {
            if (bc == null || !bc.HasCarousel) yield break;
            ModuleSampleHandling sha = Sha;
            while (sha != null && sha.Busy) { armTask = StepSha(sha.Station); yield return null; }
            if (!bc.DoorsOpen && !bc.DeployDoors()) { armFail = "#MSL_Perseverance_UI_bc_doors_arm_not_home"; yield break; }
            while (bc.CarouselBusy) { armTask = StepSha(bc.CarouselStation); yield return null; }
            if (!bc.TurnCarousel(slot)) { armFail = "#MSL_Perseverance_UI_sha_busy"; yield break; }
            while (bc.CarouselBusy) { armTask = StepSha(bc.CarouselStation); yield return null; }
        }
        // The upper door swings out past the dock approach, so the doors are released with the arm still at ready (or the
        // SHA's prep releases them as it starts).
        IEnumerator DoorsBeforeDock(ModuleBitCarousel bc)
        {
            if (bc == null || !bc.HasCarousel) yield break;
            ModuleSampleHandling sha = Sha;
            while (sha != null && sha.Busy && !bc.DoorsOpen) { armTask = StepSha(sha.Station); yield return null; }
            if (!bc.DoorsOpen && !bc.DeployDoors()) { armFail = "#MSL_Perseverance_UI_bc_doors_arm_not_home"; yield break; }
            while (bc.DoorsMoving) { armTask = StepSha(bc.CarouselStation); yield return null; }
        }
        string Step(string phase, string detail) { return KSP.Localization.Localizer.Format(phase, detail); }
        // ARM_OPS has everything the way to the carousel needs
        bool CanDock { get { return dockSlide != null && ArmPose("dock_via") != null && ArmPose("dock_approach") != null && ArmPose("dock") != null; } }
        int NearestSlide()
        {
            int best = 0; float bd = float.PositiveInfinity;
            for (int i = 0; i < dockSlide.Length; i++) { float d = PoseDist(dockSlide[i]); if (d < bd) { bd = d; best = i; } }
            return best;
        }
        // along the ring axis through DOCK_SLIDE's poses from i0 to i1 without stopping between them, slow past the teach
        // point (the posts going into or out of the cones)
        IEnumerator Slide(int i0, int i1, string where)
        {
            int step = i1 > i0 ? 1 : -1, n = Mathf.Abs(i1 - i0);
            float[][] pts = new float[n][]; float[] sp = new float[n];
            for (int k = 0; k < n; k++) { int a = i0 + step * k, b = a + step; pts[k] = dockSlide[b]; sp[k] = Mathf.Max(a, b) > dockTeachIdx ? dockSpeed : slideSpeed; }
            IEnumerator m = MovePath(pts, sp, where); while (m.MoveNext()) yield return null;
        }
        // straight back out along the ring axis to dock_approach (an aborted dock); the corer feeds back first
        // high side-turned pose (e.g. aborted carousel dock): pull straight out along the docking slide first so the
        // docking posts clear the cones cleanly, then return smoothly through dock_via
        protected override IEnumerator ReadyFromOwnPose()
        {
            Link az = ArmLink(AZ), el = ArmLink(EL);
            return CanDock && el != null && az != null && el.angle > 70f && Mathf.Abs(az.angle) > 60f ? DockToReady() : null;
        }
        IEnumerator DockToReady()
        {
            IEnumerator m;
            if (PoseDist(ArmPose("dock")) < PoseDist(ArmPose("dock_approach")))
            {
                m = RetractDockSlide("#MSL_Perseverance_UI_pose_ready"); while (m.MoveNext()) yield return null; if (armFail != null) yield break;
            }
            m = FromCarousel(); while (m.MoveNext()) yield return null;
        }
        IEnumerator RetractDockSlide(string where)
        {
            while (exFeed > 0f) { armTask = KSP.Localization.Localizer.Format("#MSL_Perseverance_UI_bx_feed_out", Mathf.RoundToInt(exFeed * 1000f)); yield return null; }
            IEnumerator m = Slide(NearestSlide(), 0, where);
            while (m.MoveNext()) yield return null;
        }
        // dock_approach -> teach point (stops there) -> seated: the posts go down into the cones, the ring turns under them,
        // preload
        IEnumerator DockIn(ModuleBitCarousel bc, string phase)
        {
            IEnumerator m;
            string teach = Step(phase, MSL.Localization.Text.Get("#MSL_Perseverance_UI_bx_teach")), seat = Step(phase, MSL.Localization.Text.Get("#MSL_Perseverance_UI_bx_seat"));
            m = Slide(NearestSlide(), dockTeachIdx, "#MSL_Perseverance_UI_pose_dock_teach"); while (m.MoveNext()) { armTask = teach; yield return null; }
            if (armFail != null) yield break;
            m = Slide(dockTeachIdx, dockSlide.Length - 1, "#MSL_Perseverance_UI_pose_carousel"); while (m.MoveNext()) { armTask = seat; yield return null; }
            if (armFail != null) yield break;
            bc.Dock(true);
            string preload = Step(phase, MSL.Localization.Text.Get("#MSL_Perseverance_UI_bx_preload"));
            for (float t = 0; t < preloadTime || bc.DockMoving; t += Time.fixedDeltaTime) { armTask = preload; yield return null; }
        }
        // seated -> teach point -> dock_approach (the ring springs back once the posts leave the cones)
        IEnumerator DockOut(ModuleBitCarousel bc, string phase)
        {
            bc.Dock(false);
            IEnumerator m;
            string unseat = Step(phase, MSL.Localization.Text.Get("#MSL_Perseverance_UI_bx_unseat")), back = Step(phase, MSL.Localization.Text.Get("#MSL_Perseverance_UI_bx_standoff"));
            int n = NearestSlide();
            if (n > dockTeachIdx) { m = Slide(n, dockTeachIdx, "#MSL_Perseverance_UI_pose_dock_teach"); while (m.MoveNext()) { armTask = unseat; yield return null; } if (armFail != null) yield break; }
            m = Slide(Mathf.Min(n, dockTeachIdx), 0, "#MSL_Perseverance_UI_pose_carousel"); while (m.MoveNext()) { armTask = back; yield return null; }
        }
        IEnumerator Chuck(string phase, string key)
        {
            string task = Step(phase, MSL.Localization.Text.Get(key));
            for (float t = 0; t < chuckTime; t += Time.fixedDeltaTime) { armTask = task; yield return null; }
        }
        // the corer fed along the drill axis to f (m, model); the held bit moves with it, eased from (p0, r0) to (p1, r1)
        IEnumerator FeedTo(float f, string phase, string key, Vector3 p0, Quaternion r0, Vector3 p1, Quaternion r1, bool ease)
        {
            float from = exFeed;
            // Hotspot 15: the feed text only changes when the millimetre value does; cache it
            // instead of running Localizer.Format every render frame
            int feedMm = int.MinValue; string feedText = null;
            while (true)
            {
                exFeed = Mathf.MoveTowards(exFeed, f, bitFeedRate * Time.fixedDeltaTime);
                if (ease && heldBit != null) { float u = Mathf.Abs(f - from) > 1e-6f ? Mathf.Clamp01((exFeed - from) / (f - from)) : 1f; heldPos = Vector3.Lerp(p0, p1, u); heldRot = Quaternion.Slerp(r0, r1, u); }
                int mm = Mathf.RoundToInt(exFeed * 1000f);
                if (mm != feedMm) { feedMm = mm; feedText = Step(phase, KSP.Localization.Localizer.Format(key, mm)); }
                armTask = feedText;
                if (Mathf.Abs(exFeed - f) < 1e-6f) break;
                yield return null;
            }
        }
        IEnumerator FeedTo(float f, string phase, string key) { return FeedTo(f, phase, key, heldPos, heldRot, heldPos, heldRot, false); }
        // the feed that brings the chuck to slot's holder at the upper door (model m), NaN if the holder is not there
        float HolderFeed(ModuleBitCarousel bc, int slot, out Vector3 lp, out Quaternion lr)
        {
            Vector3 hp; Quaternion hr; lp = Vector3.zero; lr = Quaternion.identity;
            if (turretT == null || bc.UpperBit != slot || !bc.HolderPose(slot, out hp, out hr)) return float.NaN;
            lp = turretT.InverseTransformPoint(hp); lr = Quaternion.Inverse(turretT.rotation) * hr;
            float f = Vector3.Dot(lp - corerChuck, corerAxis);
            Vector3 off = lp - corerChuck - corerAxis * f;
            return f < 0f || f > corerFeedMax || off.magnitude > .004f ? float.NaN : f;
        }
        // seated: the chuck opens, feeds over the bit in the holder, closes on it and feeds back with it
        IEnumerator Retrieve(ModuleBitCarousel bc, int slot, string phase)
        {
            Vector3 lp; Quaternion lr;
            float f = HolderFeed(bc, slot, out lp, out lr);
            if (float.IsNaN(f)) { armFail = "#MSL_Perseverance_UI_bit_not_at_door"; yield break; }
            IEnumerator m = Chuck(phase, "#MSL_Perseverance_UI_bx_chuck_open"); while (m.MoveNext()) yield return null;
            Vector3 tg = bc.BitTangs(slot);
            if (tg != Vector3.zero)
            {
                m = Index(Quarter(Vector3.SignedAngle(Quaternion.AngleAxis(corerAngle, corerAxis) * SocketRef, lr * tg, corerAxis)), phase);
                while (m.MoveNext()) yield return null;
            }
            m = FeedTo(f, phase, "#MSL_Perseverance_UI_bx_feed_in"); while (m.MoveNext()) yield return null;
            m = Chuck(phase, "#MSL_Perseverance_UI_bx_chuck_close"); while (m.MoveNext()) yield return null;
            Transform b = bc.BitFrame(slot);
            if (b != null && turretT != null) { b.SetParent(turretT, true); ToCorerFrame(b.localPosition, b.localRotation, exFeed, out heldPos, out heldRot); heldBit = b; }
            heldSlot = slot; bc.BitTaken(slot);
            m = FeedTo(0f, phase, "#MSL_Perseverance_UI_bx_feed_out"); while (m.MoveNext()) yield return null;
        }
        // seated: the corer feeds its bit into the empty holder, the chuck lets go, the corer feeds back empty
        IEnumerator Deposit(ModuleBitCarousel bc, int slot, string phase)
        {
            Vector3 lp; Quaternion lr;
            float f = HolderFeed(bc, slot, out lp, out lr);
            if (float.IsNaN(f)) { armFail = "#MSL_Perseverance_UI_bit_not_at_door"; yield break; }
            IEnumerator m;
            Vector3 tg = bc.BitTangs(slot);
            if (tg != Vector3.zero && heldBit != null)
            {
                m = Index(Vector3.SignedAngle(Quaternion.AngleAxis(corerAngle, corerAxis) * heldRot * tg, lr * tg, corerAxis), phase);
                while (m.MoveNext()) yield return null;
            }
            Vector3 p1; Quaternion r1; ToCorerFrame(lp, lr, f, out p1, out r1);
            m = FeedTo(f, phase, "#MSL_Perseverance_UI_bx_feed_in", heldPos, heldRot, p1, r1, true); while (m.MoveNext()) yield return null;
            m = Chuck(phase, "#MSL_Perseverance_UI_bx_chuck_release"); while (m.MoveNext()) yield return null;
            bc.BitReturned(slot); heldBit = null; heldSlot = -1;
            m = FeedTo(0f, phase, "#MSL_Perseverance_UI_bx_feed_out"); while (m.MoveNext()) yield return null;
        }
        // the work in one dock; the arm comes out again even when the exchange failed
        IEnumerator Docked(ModuleBitCarousel bc, string phase, IEnumerator work)
        {
            IEnumerator m = DockIn(bc, phase); while (m.MoveNext()) yield return null;
            exchanging = true;
            if (armFail == null) while (work.MoveNext()) yield return null;
            exchanging = false;
            string fail = armFail; armFail = null;
            m = DockOut(bc, phase); while (m.MoveNext()) yield return null;
            if (fail != null) armFail = fail;
        }
        // From the dock approach: the bit in the chuck (unless it is the one wanted) goes back into its own holder, then the
        // wanted bit is taken (want null: put back only). take / give: the phase shown for each.
        IEnumerator Exchange(string want, string take, string give)
        {
            ModuleBitCarousel bc = Bc;
            if (bc == null) { armFail = "#MSL_Perseverance_UI_no_carousel"; yield break; }
            IEnumerator m;
            int wantSlot = want == null ? -1 : bc.SlotOf(want), held = bc.BitOut;
            if (held >= 0 && held != wantSlot)
            {
                string phase = give ?? "#MSL_Perseverance_UI_step_put_back";
                m = Carousel(bc, bc.NameOfSlot(held)); while (m.MoveNext()) yield return null; if (armFail != null) yield break;
                m = Docked(bc, phase, Deposit(bc, held, phase)); while (m.MoveNext()) yield return null; if (armFail != null) yield break;
            }
            if (wantSlot >= 0 && bc.BitOut != wantSlot)
            {
                m = Carousel(bc, want); while (m.MoveNext()) yield return null; if (armFail != null) yield break;
                m = Docked(bc, take, Retrieve(bc, wantSlot, take)); while (m.MoveNext()) yield return null;
            }
        }
        [KSPField] public float launchBitStandoff = .05f;   // m, model scale: turret-to-ground gap the launch bit is let go at
        // Before its first exchange the arm sets the launch bit down: the corer placement, lowered until the turret is
        // launchBitStandoff over the ground, the chuck lets go and the bit drops the last few cm, then back to ready.
        // No ground under the placement: the op stops with the bit still in the chuck.
        IEnumerator DropLaunchBit()
        {
            if (!launchBit) yield break;
            if (turretT == null || !HasLaunchBit) { launchBit = false; yield break; }   // a model without one
            IEnumerator m = Placed(PlaceDrill, launchBitStandoff, "Corer", ReleaseLaunchBit()); while (m.MoveNext()) yield return null;
        }
        IEnumerator ReleaseLaunchBit()
        {
            string phase = "#MSL_Perseverance_UI_step_launch_bit";
            IEnumerator m = Chuck(phase, "#MSL_Perseverance_UI_bx_chuck_release"); while (m.MoveNext()) yield return null;
            launchLetGo = true;
            CorerMesh lb = null; foreach (CorerMesh c in corer) if (c.launch && c.t != null) { lb = c; break; }
            Vector3 g = FlightGlobals.getGeeForceAtPosition(lb.t.position), dn = g.normalized, start = lb.t.position, v = Vector3.zero, off = Vector3.zero;
            // from the bit's lowest point: its bounds' centre, less their half depth along the fall
            float half = 0f;
            if (lb.r != null)
            {
                Bounds b = new Bounds(); bool any = false;
                foreach (Renderer r in lb.r) if (r != null) { if (any) b.Encapsulate(r.bounds); else { b = r.bounds; any = true; } }
                if (any) { start = b.center; half = Mathf.Abs(b.extents.x * dn.x) + Mathf.Abs(b.extents.y * dn.y) + Mathf.Abs(b.extents.z * dn.z); }
            }
            RaycastHit hit;
            float fall = Physics.Raycast(start, dn, out hit, 20f, 1 << 15) ? Mathf.Max(0f, hit.distance - half) : 1.5f;
            string task = Step(phase, MSL.Localization.Text.Get("#MSL_Perseverance_UI_bx_falling"));
            for (float t = 0; t < 3f && off.magnitude < fall; t += Time.fixedDeltaTime)
            {
                v += g * Time.fixedDeltaTime; off += v * Time.fixedDeltaTime;
                launchDrop = turretT.InverseTransformVector(off);
                armTask = task;
                yield return null;
            }
            LaunchBitGone();
            ScreenMessages.PostScreenMessage(MSL.Localization.Text.Get("#MSL_Perseverance_UI_launch_bit_dropped"), 4f);
        }
        // ready <-> carousel through compact high-arch dock_via in one continuous fluid sweep (no stop at dock_via)
        IEnumerator ToCarousel() { return MovePath(new[] { ArmPose("dock_via"), ArmPose("dock_approach") }, null, "#MSL_Perseverance_UI_pose_carousel"); }
        IEnumerator FromCarousel() { return MovePath(new[] { ArmPose("dock_via"), PoseReady }, null, "#MSL_Perseverance_UI_pose_ready"); }
        // ready -> carousel -> exchange (see Exchange) -> ready
        IEnumerator BitSwap(string want, string take, string give)
        {
            IEnumerator m = GoReady(); while (m.MoveNext()) yield return null; if (armFail != null) yield break;
            m = DropLaunchBit(); while (m.MoveNext()) yield return null; if (armFail != null) yield break;
            m = DoorsBeforeDock(Bc); while (m.MoveNext()) yield return null; if (armFail != null) yield break;
            m = ToCarousel(); while (m.MoveNext()) yield return null; if (armFail != null) yield break;
            m = Exchange(want, take, give); while (m.MoveNext()) yield return null; if (armFail != null) yield break;
            m = FromCarousel(); while (m.MoveNext()) yield return null;
        }
        IEnumerator CoreWork(bool abrade)
        {
            float time = abrade ? abradeTime : coreTime;
            corerWork = Mathf.Max(.1f, time); drillT = 0f; corerMode = abrade ? CORER_ABRADE : CORER_CORE;
            // Hotspot 15: the remaining-seconds text only changes once per second; cache it instead
            // of running the params-boxing Localizer.Format every render frame
            int coreSecs = int.MinValue; string coreText = null;
            while (drillT < time)
            {
                double need = coreECs * Time.fixedDeltaTime;
                if (!ArmPlaced || vessel.srfSpeed > .1 || part.RequestResource("ElectricCharge", need) < need * .95) { drillT = -1f; corerMode = CORER_OFF; armFail = "#MSL_Perseverance_UI_drill_lost"; yield break; }
                drillT += Time.fixedDeltaTime;
                if (drillT >= time) break;
                int secs = Mathf.CeilToInt(time - drillT);
                if (secs != coreSecs) { coreSecs = secs; coreText = KSP.Localization.Localizer.Format(abrade ? "#MSL_Perseverance_UI_abrading" : "#MSL_Perseverance_UI_coring", secs); }
                armTask = coreText;
                yield return null;
            }
            drillT = -1f; corerMode = CORER_OFF;
            if (!abrade)
            {
                ModuleSampleHandling sha = Sha;
                if (sha == null) { armFail = "#MSL_Perseverance_UI_no_aca"; yield break; }
                sha.SetFilled(vessel.mainBody.name, Biome(vessel));
            }
        }
        IEnumerator Timed(float seconds, string key, string experiment)
        {
            IEnumerator m = Dwell(seconds, key);
            while (m.MoveNext()) { if (!ArmPlaced) { armFail = "#MSL_Perseverance_UI_arm_lost"; yield break; } yield return null; }
            if (experiment != null) RunExperiment(experiment);
        }
        // Mastcam-Z turned to the presented bit for the dwell, then back
        IEnumerator Present()
        {
            float[] pr = ArmPose("present"); if (pr == null) yield break;
            IEnumerator m = Move(pr, Order("present", AllTogether), "#MSL_Perseverance_UI_pose_present"); while (m.MoveNext()) yield return null; if (armFail != null) yield break;
            bool aim = MastUp && !float.IsNaN(presentMast.x);
            if (aim) { mastHome = new Vector2(mastAz, mastEl); mastAimed = true; mastAz = presentMast.x; mastEl = -presentMast.y; }   // Mast_Pitch turns the camera down for +
            m = Dwell(presentDwell, "#MSL_Perseverance_UI_step_present"); while (m.MoveNext()) yield return null;
            if (mastAimed) { mastAz = mastHome.x; mastEl = mastHome.y; mastAimed = false; }
            m = Move(PoseReady, Order("present_back", AllTogether), "#MSL_Perseverance_UI_pose_ready"); while (m.MoveNext()) yield return null;
        }

        IEnumerator OpCore()
        {
            ModuleSampleHandling sha = Sha; ModuleBitCarousel bc = Bc;
            if (sha == null) { armFail = "#MSL_Perseverance_UI_no_aca"; yield break; }
            if (bc == null) { armFail = "#MSL_Perseverance_UI_no_carousel"; yield break; }
            if (!CanDock) { armFail = "#MSL_Perseverance_UI_sha_failed"; yield break; }
            if (!sha.BitTube && sha.EmptyTubes <= 0) { armFail = "#MSL_Perseverance_UI_no_empty_tube"; yield break; }
            if (sha.Busy) { armFail = "#MSL_Perseverance_UI_sha_busy"; yield break; }
            IEnumerator m;
            if (!sha.BitFilled)
            {
                // the SHA readies a tube in a bit while the arm goes to the carousel
                bool prep = !sha.BitTube;
                if (prep && !sha.StartSequence("prep")) { armFail = "#MSL_Perseverance_UI_sha_busy"; yield break; }
                m = GoReady(); while (m.MoveNext()) yield return null; if (armFail != null) yield break;
                m = DropLaunchBit(); while (m.MoveNext()) yield return null; if (armFail != null) yield break;
                m = DoorsBeforeDock(bc); while (m.MoveNext()) yield return null; if (armFail != null) yield break;
                m = ToCarousel(); while (m.MoveNext()) yield return null; if (armFail != null) yield break;
                m = WaitSha(sha, prep); while (m.MoveNext()) yield return null; if (armFail != null) yield break;
                if (!sha.BitTube) { armFail = "#MSL_Perseverance_UI_sha_failed"; yield break; }
                m = Exchange("core", "#MSL_Perseverance_UI_step_take_bit", null); while (m.MoveNext()) yield return null; if (armFail != null) yield break;
                m = FromCarousel(); while (m.MoveNext()) yield return null; if (armFail != null) yield break;
                m = Placed(PlaceDrill, -1f, "Corer", CoreWork(false)); while (m.MoveNext()) yield return null; if (armFail != null) yield break;
                if (!sha.BitFilled) { armFail = "#MSL_Perseverance_UI_sha_failed"; yield break; }
                m = Present(); while (m.MoveNext()) yield return null; if (armFail != null) yield break;
            }
            // A retry resumes with the original core, whether the bit is still in the chuck or already returned.
            string biome = sha.FilledBiome;
            if (bc.BitOut >= 0) { m = BitSwap(null, null, "#MSL_Perseverance_UI_step_return_bit"); while (m.MoveNext()) yield return null; if (armFail != null) yield break; }
            if (!sha.StartProcess()) { armFail = "#MSL_Perseverance_UI_sha_busy"; yield break; }
            m = WaitSha(sha); while (m.MoveNext()) yield return null; if (armFail != null) yield break;
            ScreenMessages.PostScreenMessage(KSP.Localization.Localizer.Format("#MSL_Perseverance_UI_tube_sealed", biome, sha.SealedTubes, sha.EmptyTubes), 5f);
        }
        IEnumerator OpAbrade()
        {
            if (Bc == null) { armFail = "#MSL_Perseverance_UI_no_carousel"; yield break; }
            if (!CanDock) { armFail = "#MSL_Perseverance_UI_sha_failed"; yield break; }
            IEnumerator m = BitSwap("abrade", "#MSL_Perseverance_UI_step_take_abrader", null); while (m.MoveNext()) yield return null; if (armFail != null) yield break;
            m = Placed(PlaceDrill, -1f, "Abrader", CoreWork(true)); while (m.MoveNext()) yield return null; if (armFail != null) yield break;
            Placement p;
            if (armPlaces.TryGetValue("gdrt", out p)) { m = Placed(p, gdrtStandoff, "gDRT", Timed(puffTime, "#MSL_Perseverance_UI_step_puff", null)); while (m.MoveNext()) yield return null; if (armFail != null) yield break; }
            m = Placed(PlaceMahli, mahliStandoff, mahliTool, Timed(watsonDwell, "#MSL_Perseverance_UI_step_closeup", "MSL_MAHLI")); while (m.MoveNext()) yield return null; if (armFail != null) yield break;
            if (armPlaces.TryGetValue("sherloc", out p)) { m = Placed(p, sherlocStandoff, "SHERLOC", Timed(sherlocTime, "#MSL_Perseverance_UI_step_sherloc", null)); while (m.MoveNext()) yield return null; if (armFail != null) yield break; }
            m = Placed(PlaceApxs, apxsStandoff, apxsTool, ApxsWork()); while (m.MoveNext()) yield return null; if (armFail != null) yield break;
            m = BitSwap(null, null, "#MSL_Perseverance_UI_step_return_abrader"); while (m.MoveNext()) yield return null;
        }
        IEnumerator OpDropTube()
        {
            ModuleSampleHandling sha = Sha;
            if (sha == null) { armFail = "#MSL_Perseverance_UI_no_aca"; yield break; }
            if (sha.SealedTubes == 0) { armFail = "#MSL_Perseverance_UI_no_sealed_tube"; yield break; }
            IEnumerator m = GoReady(); while (m.MoveNext()) yield return null; if (armFail != null) yield break;
            if (!sha.StartSequence("drop")) { armFail = "#MSL_Perseverance_UI_sha_busy"; yield break; }
            m = WaitSha(sha); while (m.MoveNext()) yield return null; if (armFail != null) yield break;
            float[] look = ArmPose("cache_look"); if (look == null) yield break;
            m = Move(look, Order("cache_look", AllTogether), "#MSL_Perseverance_UI_pose_cache_look"); while (m.MoveNext()) yield return null; if (armFail != null) yield break;
            m = Dwell(cacheDwell, "#MSL_Perseverance_UI_step_cache_look"); while (m.MoveNext()) yield return null;
            Vessel t = sha.LastDropped;
            if (t != null && t.loaded)
            {
                Vector3 up = (t.transform.position - vessel.mainBody.position).normalized;
                bool standing = Vector3.Angle(t.transform.up, up) < 30f;
                ScreenMessages.PostScreenMessage(MSL.Localization.Text.Get(standing ? "#MSL_Perseverance_UI_tube_standing" : "#MSL_Perseverance_UI_tube_lying"), 5f);
            }
            m = Move(PoseReady, Order("cache_look_back", AllTogether), "#MSL_Perseverance_UI_pose_ready"); while (m.MoveNext()) yield return null;
        }

        [KSPEvent(guiActive = false, guiName = "#MSL_Perseverance_UI_Core_sample", groupName = "arm", groupDisplayName = "#MSL_Perseverance_UI_grp_Arm", groupStartCollapsed = true)]
        public void CoreSample() { StartArmOp(MSL.Localization.Text.Get("#MSL_Perseverance_UI_Core_sample"), OpCore()); }
        [KSPEvent(guiActive = false, guiName = "#MSL_Perseverance_UI_Abrade", groupName = "arm", groupDisplayName = "#MSL_Perseverance_UI_grp_Arm", groupStartCollapsed = true)]
        public void ArmAbrade() { StartArmOp(MSL.Localization.Text.Get("#MSL_Perseverance_UI_Abrade"), OpAbrade()); }
        [KSPEvent(guiActive = false, guiName = "#MSL_Perseverance_UI_Drop_tube", groupName = "arm", groupDisplayName = "#MSL_Perseverance_UI_grp_Arm", groupStartCollapsed = true)]
        public void DropTube() { StartArmOp(MSL.Localization.Text.Get("#MSL_Perseverance_UI_Drop_tube"), OpDropTube()); }
        // shown only when the rover has the parts the op needs (looked up afresh: this runs only when the panel changes)
        protected override void UpdateArmUIExtra(bool arm)
        {
            bool idle = arm && armOp == null;
            bool sha = idle && RoverParts.Find<ModuleSampleHandling>(part) != null, bc = idle && RoverParts.Find<ModuleBitCarousel>(part) != null;
            Events["CoreSample"].guiActive = sha && bc;
            Events["ArmAbrade"].guiActive = bc;
            Events["DropTube"].guiActive = sha;
        }
        // coring and abrasion take the drill and DRT ops' place
        protected override bool HideArmOp(string e) { return e == "ArmDrt" || e == "DrillSample"; }
    }
}
