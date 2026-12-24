// Perseverance sample handling arm (SHA) in the belly bay: Z stage, shoulder and elbow, turned kinematically from
// sliders while the belly pan is off. A step that would carry the elbow or the end effector further past the bay wall
// is refused and its slider set back to where the joint stopped. The joints are plain frames of the ACA part's model
// (the caching assembly is a part of its own on the rover), not rig links: no mass and no colliders.
// The bit carousel (ModuleBitCarousel, on the rover body): before a sequence that reaches into it, its doors are
// released and its rotor turned so a coring bit faces the lower opening. Without one, those sequences do not start.
// Sequences are planned dynamically at runtime via the shortest-path C-space planner (PLANNER node: global multi-branch
// Viterbi DP + 16-neighbor fine-grid A* + visibility string-pulling + adaptive shallow/deep transfer lift + coordinated
// straight-line joint interpolation), using real individual physical storage stations (STORAGE: 35 STSA + 3 DVT = 38)
// and all 7 Seal Dispensers (DISPENSER: D1..D7) with their 8 real movable FMPB covers (COVER: VS + D1..D7):
// Every stored tube rides in its own Fluidic Glove (Silverman & Lin 2020); the end effector's ball-lock plunger grips
// the glove, never the tube. Each STORAGE slot frame carries the glove mesh and the tube mesh (STORAGE tube = ...), so
// the glove and its tube are carried visibly between stations:
//   prep     takes the next unused glove+tube from its own slot, inserts the tube into a coring bit in the bit
//            carousel, and returns the empty glove to its sheath
//   process  removes VS & active dispenser covers to Primary CPL, takes the empty glove, collects the filled tube from
//            the bit, vision, volume probe, vision, active seal dispenser, vision, sealing station, vision, stores the
//            sealed tube in its glove back in its slot, refits covers
//   drop     takes the oldest sealed tube in its glove from its slot, vision, the sealing station grips the tube and
//            kicks it out onto Mars, the arm carries the detached glove to the Drop-off Station and seats it there
// The demo sequence (prep + process) walks through the slots and the 7 dispensers one run at a time (demoCursor).
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
namespace MSLPerseverance
{
    public class ModuleSampleHandling : PartModule
    {
        [KSPField] public float turnRate = 15f; // deg/s [GAME]
        [KSPField] public float liftRate = 8f;  // mm/s [GAME]
        [KSPField] public int tubeCount = 38;   // sample tubes on board (35 STSA + 3 DVT; witness tubes static)
        [KSPField] public string tubePart = "MSL_Perseverance_SampleTube";
        [KSPField] public string tubeModel = "MarsScienceLab/Assets/MSL_Perseverance_SampleTube";
        [KSPField] public string tubeFrame = "SHA_EE";
        [KSPField] public string tubeOffset = "0,0.057,0";  // tube centre in the end effector frame (Unity, model m)
        [KSPField] public float dropHeight = .59f;          // m: body-root Unity y of the tube centre as it leaves the bay
        // The belly pan is its own part (ModulePerseveranceBellyPan) on the rover's belly node: while it is on, the
        // arm is locked in the bay. It is jettisoned (in flight) and never refitted.
        // Hotspot 11: the belly pan reference is cached - Update ran PanOn (a full children scan
        // with FindModuleImplementing) every frame. The pan is never refitted in flight: once the
        // cached reference goes away (decoupled) PanOn stays false without re-scanning; an editor
        // craft change re-opens the search.
        ModulePerseveranceBellyPan panCache;
        bool panSearched;
        bool PanOn
        {
            get
            {
                if (!panSearched)
                {
                    panCache = RoverParts.Attached<ModulePerseveranceBellyPan>(Rover);
                    panSearched = true;
                }
                if (panCache == null) return false;
                Part p = panCache.part;
                if (p != null && !panCache.isDecoupled && p.parent != null && p.parent == Rover) return true;
                panCache = null;   // jettisoned (or it left the rover): the arm stays free
                return false;
            }
        }
        void InvalidatePanCache() { panCache = null; panSearched = false; }
        void OnCraftModified(ShipConstruct ship) { InvalidatePanCache(); roverSearched = false; }
        Part roverPart;
        bool roverSearched;
        Transform roverParent;
        // Hotspot 11: a miss used to re-run the two-level parent chain every frame; the miss is
        // cached too and re-searched only when the part's parent changes
        Part Rover
        {
            get
            {
                if (!roverSearched || part.transform.parent != roverParent ||
                    roverPart != null && roverPart != part && roverPart != part.parent)
                {
                    roverParent = part.transform.parent;
                    roverPart = RoverParts.Rover(part);
                    roverSearched = true;
                }
                return roverPart;
            }
        }
        readonly Sibling<ModuleBitCarousel> bcRef = new Sibling<ModuleBitCarousel>();
        readonly Sibling<ModulePerseveranceRig> rigRef = new Sibling<ModulePerseveranceRig>();
        ModuleBitCarousel Bc { get { return bcRef.Get(part); } }
        ModulePerseveranceRig Rig { get { return rigRef.Get(part); } }
        [KSPField(isPersistant = true)] public bool stowing = false;
        [KSPField(isPersistant = true)] public int emptyTubes = -1;   // -1: not counted yet (tubeCount)
        [KSPField(isPersistant = true)] public int droppedTubes = 0;
        [KSPField(isPersistant = true)] public bool bitTube = false; // an empty tube waits in a coring bit in the carousel
        [KSPField(isPersistant = true)] public string slotStates = ""; // 38-char state per storage slot: 0=unused,1=out,2=sealed,3=dropped
        [KSPField(isPersistant = true)] public int activeSlot = -1;    // storage slot whose tube is currently in the coring bit
        [KSPField(isPersistant = true)] public string filledBody = "";  // the core in the bit's tube, not yet processed ("": none)
        [KSPField(isPersistant = true)] public string filledBiome = "";
        [KSPField(isPersistant = true)] public double filledUT = 0;
        [KSPField(isPersistant = true)] public int sealsUsed = 0;      // seals dispensed so far (rotates through D1..D7)
        [KSPField(isPersistant = true)] public int demoCursor = 0;     // demo runs so far: picks the next slot and dispenser
        [KSPField(isPersistant = true)] public int lastDroppedGloveSlot = -1; // slot whose glove sits in the drop-off station
        [KSPField] public float tubeSlide = .8f;                  // s: the tube sliding home into its bit, or out to the SHA's gripper [GAME]
        [KSPField] public float gripRate = 60f, ramRate = 20f;           // deg/s, mm/s: sealing station gripper and ram [GAME]
        [KSPField(guiActive = true, guiActiveEditor = true, guiName = "#MSL_Perseverance_UI_SHA_state", groupName = "sha", groupDisplayName = "#MSL_Perseverance_UI_grp_SHA", groupStartCollapsed = true)] public string state = "";
        [KSPField(guiActive = true, guiActiveEditor = true, guiName = "#MSL_Perseverance_UI_SHA_tubes", groupName = "sha", groupDisplayName = "#MSL_Perseverance_UI_grp_SHA", groupStartCollapsed = true)] public string tubeInfo = "";
        // Slider ranges are placeholders; OnStart sets them from the JOINT stops.
        [KSPField(isPersistant = true, guiActive = true, guiActiveEditor = true, guiName = "#MSL_Perseverance_UI_SHA_Lift", guiFormat = "F0", guiUnits = " mm", groupName = "sha", groupDisplayName = "#MSL_Perseverance_UI_grp_SHA", groupStartCollapsed = true)]
        [UI_FloatRange(scene = UI_Scene.All, minValue = 0, maxValue = 50, stepIncrement = 1)] public float lift;
        [KSPField(isPersistant = true, guiActive = true, guiActiveEditor = true, guiName = "#MSL_Perseverance_UI_SHA_Shoulder", guiFormat = "F0", guiUnits = "°", groupName = "sha", groupDisplayName = "#MSL_Perseverance_UI_grp_SHA", groupStartCollapsed = true)]
        [UI_FloatRange(scene = UI_Scene.All, minValue = -180, maxValue = 180, stepIncrement = 1)] public float shoulder;
        [KSPField(isPersistant = true, guiActive = true, guiActiveEditor = true, guiName = "#MSL_Perseverance_UI_SHA_Elbow", guiFormat = "F0", guiUnits = "°", groupName = "sha", groupDisplayName = "#MSL_Perseverance_UI_grp_SHA", groupStartCollapsed = true)]
        [UI_FloatRange(scene = UI_Scene.All, minValue = -25, maxValue = 300, stepIncrement = 1)] public float elbow;

        const int SLOT_UNUSED = SlotRecord.UNUSED, SLOT_OUT = SlotRecord.OUT, SLOT_SEALED = SlotRecord.SEALED, SLOT_DROPPED = SlotRecord.DROPPED;
        static readonly Dictionary<string, string> fieldOf = new Dictionary<string, string> { { "SHA_Lift", "lift" }, { "SHA_Shoulder", "shoulder" }, { "SHA_Elbow", "elbow" } };
        const int J_LIFT = 0, J_SHOULDER = 1, J_ELBOW = 2;
        // kind: which slider drives the joint (J_*), read and written directly instead of through Fields' reflection
        class Joint { public string name, field; public int kind; public bool slide; public Vector3 axis, pos0; public Quaternion rot0; public float lo, hi, cur; public Transform t; }
        class Point { public Transform t; public Vector2 lo, hi; }
        class Tube { public string body, biome; public double ut; public int slot = -1; }
        class StorageSlot { public int state; public Vector2 px; public Transform t, tube, homeParent; public Vector3 homePos; public Quaternion homeRot; }
        class Dispenser { public int capacity; public Vector2 px; }
        class Cover { public string off, on, park, unpark; public int dispenser = -1; public Transform t, homeParent; public Vector3 homePos, parkPos; public Quaternion homeRot; public bool held, parked; }

        readonly List<Joint> joints = new List<Joint>();
        readonly List<Point> points = new List<Point>();
        List<ShaStep> steps = new List<ShaStep>();
        string running = "";
        int stepIndex = -1; float held;
        readonly List<Tube> sealedTubes = new List<Tube>();
        readonly List<StorageSlot> storageSlots = new List<StorageSlot>();
        readonly List<Dispenser> dispensers = new List<Dispenser>();
        bool sealComplete;
        int runSlot = -1, runDisp = 0;
        bool carryingGlove = false;
        Transform root, bellows; Vector3 bellowsAxis; float bellowsLength = 66f;
        GameObject tubeShown;
        bool ready, blocked;
        bool wantTubeIn;   // the saved empty tube goes back into its coring bit once the carousel is found
        readonly List<Cover> covers = new List<Cover>();
        ShaPlanner planner;
        // Coordinated straight-line segment state during automated sequence execution
        bool segActive = false;
        readonly float[] seg0 = new float[3], seg1 = new float[3];   // segment start / end per J_* slider
        float segTime, segElapsed;
        float[] jointPrev;                                      // joint values before this frame's step (reused)
        GameObject tubeIn; Vector3 tubeIn0; Quaternion tubeIn0R = Quaternion.identity; float tubeInT, tubeInWant = 1f;
        Transform grip, ram; Vector3 gripAxis, ramAxis, ramPos0; Quaternion gripRot0;
        float gripMin = -35f, gripMax = 20f, ramMax = 10f, gripCur, gripWant, ramCur, ramWant;
        Coroutine sealing, releasing;
        bool begun;
        Coroutine prepare; string prepLabel = "";

        public bool Busy { get { return stepIndex >= 0 || stowing || prepare != null || releasing != null; } }
        bool Home { get { foreach (Joint j in joints) if (j.cur != 0f) return false; return true; } }
        // at home and doing nothing: the carousel's lower door, which swings into the bay, may be released
        public bool Parked { get { return Home && stepIndex < 0 && !stowing; } }
        // a sequence is under way (the arm may be reaching into the carousel)
        public bool Sequencing { get { return stepIndex >= 0; } }
        public bool Failed { get; private set; }
        public bool BitTube { get { return bitTube; } }
        // The bit retains the core in the save until the sealed tube reaches storage.
        public bool BitFilled { get { return bitTube && !string.IsNullOrEmpty(filledBody); } }
        public string FilledBiome { get { return filledBiome; } }
        public int EmptyTubes { get { return emptyTubes; } }
        public int SealedTubes { get { return sealedTubes.Count; } }
        public Vessel LastDropped { get; private set; }
        // Hotspot 15: the rig's wait loops read this every render frame while a sequence runs;
        // the text is cached per step label instead of concatenating and looking it up each time
        string stationLabel, stationText;
        public string Station
        {
            get
            {
                string label = stepIndex >= 0 ? steps[stepIndex].label : prepare != null ? prepLabel : null;
                if (label == null) return "";
                if (label != stationLabel)
                {
                    stationLabel = label;
                    stationText = MSL.Localization.Text.Get("#MSL_Perseverance_UI_SHA_at_" + label);
                }
                return stationText;
            }
        }


        int NextUnusedSlot()
        {
            for (int i = 0; i < storageSlots.Count; i++) if (storageSlots[i].state == SLOT_UNUSED) return i;
            return -1;
        }
        int ActiveDispenserIndex()
        {
            if (dispensers.Count == 0) return 0;
            int rem = sealsUsed;
            for (int i = 0; i < dispensers.Count; i++)
            {
                if (rem < dispensers[i].capacity) return i;
                rem -= dispensers[i].capacity;
            }
            return dispensers.Count - 1;
        }
        void SaveSlotStates()
        {
            if (storageSlots.Count == 0) return;
            int[] states = new int[storageSlots.Count];
            for (int i = 0; i < states.Length; i++) states[i] = storageSlots[i].state;
            slotStates = SlotRecord.Write(states, out emptyTubes);
        }
        void InitSlotStates()
        {
            if (storageSlots.Count == 0) return;
            int[] tubeSlots = new int[sealedTubes.Count];
            for (int t = 0; t < tubeSlots.Length; t++) tubeSlots[t] = sealedTubes[t].slot;
            int[] states;
            if (!SlotRecord.Read(slotStates, storageSlots.Count, tubeSlots, out states))
            {
                states = SlotRecord.Seed(storageSlots.Count, droppedTubes, tubeSlots, bitTube, ref activeSlot);
                if (sealsUsed == 0) sealsUsed = sealedTubes.Count + droppedTubes;
            }
            for (int i = 0; i < states.Length; i++) storageSlots[i].state = states[i];
            for (int t = 0; t < tubeSlots.Length; t++) sealedTubes[t].slot = tubeSlots[t];
            SaveSlotStates();
            SyncStorageVisuals();
        }
        void SyncStorageVisuals()
        {
            carryingGlove = false;
            for (int i = 0; i < storageSlots.Count; i++)
            {
                StorageSlot sl = storageSlots[i];
                if (sl.t == null || sl.homeParent == null) continue;
                bool dropped = sl.state == SLOT_DROPPED && i == lastDroppedGloveSlot && planner != null;
                sl.t.SetParent(sl.homeParent, false); sl.t.localPosition = dropped ? planner.dropoffPos : sl.homePos; sl.t.localRotation = sl.homeRot;
                // unused / sealed: glove + tube in the sheath; out: the empty glove waits while its tube is in a bit;
                // dropped: only the last detached glove stays visible, seated in the drop-off station
                sl.t.gameObject.SetActive(sl.state != SLOT_DROPPED || dropped);
                SetSlotTube(i, sl.state == SLOT_UNUSED || sl.state == SLOT_SEALED);
            }
        }
        bool HasSlot(int i) { return i >= 0 && i < storageSlots.Count && storageSlots[i].t != null; }
        void SetSlotTube(int i, bool on) { if (i >= 0 && i < storageSlots.Count && storageSlots[i].tube != null) storageSlots[i].tube.gameObject.SetActive(on); }
        // The end effector's plunger locks into the glove: the glove (with its tube when it has one) rides on SHA_EE,
        // keeping the exact pose it had in the sheath.
        void CarrySlot(int i, bool tube)
        {
            Transform ee = part.FindModelTransform(tubeFrame);
            if (!HasSlot(i) || ee == null) return;
            StorageSlot sl = storageSlots[i];
            sl.t.gameObject.SetActive(true); sl.t.SetParent(ee, true); SetSlotTube(i, tube); carryingGlove = true;
        }
        void SeatSlot(int i, bool tube)
        {
            if (!HasSlot(i)) return;
            StorageSlot sl = storageSlots[i];
            if (sl.homeParent != null) { sl.t.SetParent(sl.homeParent, false); sl.t.localPosition = sl.homePos; sl.t.localRotation = sl.homeRot; }
            sl.t.gameObject.SetActive(true); SetSlotTube(i, tube); carryingGlove = false;
        }
        int DemoSlot()
        {
            int n = storageSlots.Count;
            for (int k = 0; k < n; k++)
            {
                int i = (int)Mathf.Repeat(demoCursor + k, n);
                if (storageSlots[i].state == SLOT_UNUSED && storageSlots[i].t != null) return i;
            }
            return n > 0 ? (int)Mathf.Repeat(demoCursor, n) : -1;
        }

        public override void OnLoad(ConfigNode node)
        {
            base.OnLoad(node);
            sealedTubes.Clear();
            foreach (ConfigNode n in node.GetNodes("TUBE"))
            {
                Tube t = new Tube { body = n.GetValue("body") ?? "", biome = n.GetValue("biome") ?? "" };
                double.TryParse(n.GetValue("ut"), NumberStyles.Float, CultureInfo.InvariantCulture, out t.ut);
                int sl = -1;
                if (n.HasValue("slot")) int.TryParse(n.GetValue("slot"), NumberStyles.Integer, CultureInfo.InvariantCulture, out sl);
                t.slot = sl;
                sealedTubes.Add(t);
            }
        }
        public override void OnSave(ConfigNode node)
        {
            if (ready) SaveSlotStates();   // a start stopped by a missing transform has no full slot list: keep the saved record
            base.OnSave(node);
            foreach (Tube t in sealedTubes)
            {
                ConfigNode n = node.AddNode("TUBE");
                n.AddValue("body", t.body); n.AddValue("biome", t.biome); n.AddValue("ut", t.ut.ToString("R", CultureInfo.InvariantCulture));
                if (t.slot >= 0) n.AddValue("slot", t.slot.ToString(CultureInfo.InvariantCulture));
            }
        }

        public override void OnStart(StartState st)
        {
            base.OnStart(st);
            // Hotspot 11: an editor craft change (the pan re-fitted or removed) re-opens the caches
            GameEvents.onEditorShipModified.Add(OnCraftModified);
            if (emptyTubes < 0) emptyTubes = tubeCount;
            ConfigNode config = null;
            foreach (ConfigNode m in part.partInfo.partConfig.GetNodes("MODULE"))
                if (m.GetValue("name") == "ModuleSampleHandling") config = m;
            if (config == null) return;
            foreach (ConfigNode n in config.GetNodes("JOINT"))
            {
                Joint j = new Joint(); j.name = n.GetValue("name"); j.slide = n.GetValue("type") == "slide"; j.axis = MSL.Modules.Vec(n.GetValue("axis"));
                j.lo = MSL.Modules.Number(n.GetValue("min")); j.hi = MSL.Modules.Number(n.GetValue("max")); j.t = part.FindModelTransform(j.name);
                if (j.t == null || !fieldOf.TryGetValue(j.name, out j.field)) { Missing(j.name); return; }
                j.kind = j.field == "lift" ? J_LIFT : j.field == "shoulder" ? J_SHOULDER : J_ELBOW;
                j.pos0 = j.t.localPosition; j.rot0 = j.t.localRotation; joints.Add(j);
                BaseField f = Fields[j.field];
                UI_FloatRange r = (UI_FloatRange)f.uiControlFlight; r.minValue = j.lo; r.maxValue = j.hi;
                r = (UI_FloatRange)f.uiControlEditor; r.minValue = j.lo; r.maxValue = j.hi;
                Set(j, Mathf.Clamp(Get(j), j.lo, j.hi));
            }
            foreach (ConfigNode n in config.GetNodes("POINT"))
            {
                string nm = n.GetValue("name");
                Point p = new Point { t = part.FindModelTransform(nm) };
                if (p.t == null) { Missing(nm); return; }
                p.lo = MSL.Modules.V2(n.GetValue("boxMin")); p.hi = MSL.Modules.V2(n.GetValue("boxMax")); points.Add(p);
            }
            ConfigNode b = config.GetNode("BELLOWS");
            if (b != null)
            {
                bellows = part.FindModelTransform(b.GetValue("name"));
                if (bellows == null) { Missing(b.GetValue("name")); return; }
                bellowsAxis = MSL.Modules.Vec(b.GetValue("axis")); bellowsLength = MSL.Modules.Number(b.GetValue("length"));
            }
            ConfigNode sn = config.GetNode("SEAL");
            if (sn != null)
            {
                grip = part.FindModelTransform(sn.GetValue("grip")); ram = part.FindModelTransform(sn.GetValue("ram"));
                if (grip == null) { Missing(sn.GetValue("grip")); return; }
                if (ram == null) { Missing(sn.GetValue("ram")); return; }
                gripAxis = MSL.Modules.Vec(sn.GetValue("gripAxis")); ramAxis = MSL.Modules.Vec(sn.GetValue("ramAxis"));
                gripMin = MSL.Modules.Number(sn.GetValue("gripMin")); gripMax = MSL.Modules.Number(sn.GetValue("gripMax")); ramMax = MSL.Modules.Number(sn.GetValue("ramMax"));
                gripRot0 = grip.localRotation; ramPos0 = ram.localPosition;
            }
            foreach (ConfigNode n in config.GetNodes("COVER"))
            {
                Transform ct = part.FindModelTransform(n.GetValue("name"));
                if (ct == null) { Missing(n.GetValue("name")); return; }
                int disp = -1;
                if (n.HasValue("dispenser")) int.TryParse(n.GetValue("dispenser"), NumberStyles.Integer, CultureInfo.InvariantCulture, out disp);
                covers.Add(new Cover
                {
                    dispenser = disp, t = ct, homeParent = ct.parent, homePos = ct.localPosition, homeRot = ct.localRotation,
                    off = n.GetValue("off") ?? "", on = n.GetValue("on") ?? "", park = n.GetValue("park") ?? "",
                    unpark = n.GetValue("unpark") ?? "", parkPos = MSL.Modules.Vec(n.GetValue("parkPosition"))
                });
            }
            foreach (ConfigNode n in config.GetNodes("STORAGE"))
            {
                string nm = n.GetValue("name");
                Transform stT = part.FindModelTransform(nm);
                if (stT == null) { Missing(nm); return; }
                string tn = n.GetValue("tube");
                storageSlots.Add(new StorageSlot
                {
                    px = MSL.Modules.V2(n.GetValue("pos")), t = stT, tube = string.IsNullOrEmpty(tn) ? null : part.FindModelTransform(tn), homeParent = stT.parent,
                    homePos = stT.localPosition, homeRot = stT.localRotation, state = SLOT_UNUSED
                });
            }
            foreach (ConfigNode n in config.GetNodes("DISPENSER"))
            {
                dispensers.Add(new Dispenser
                {
                    capacity = int.Parse(n.GetValue("capacity"), CultureInfo.InvariantCulture),
                    px = MSL.Modules.V2(n.GetValue("pos"))
                });
            }
            ConfigNode pn = config.GetNode("PLANNER");
            if (pn != null) planner = ShaPlanner.Load(pn);
            if (joints.Count == 0) return;
            jointPrev = new float[joints.Count];
            root = joints[0].t.parent;
            foreach (Joint j in joints) { j.cur = Mathf.Clamp(Get(j), j.lo, j.hi); Pose(j); }
            wantTubeIn = bitTube && HighLogic.LoadedSceneIsFlight;
            InitSlotStates();
            ready = true;
            UpdateUI();
        }
        public void OnDestroy() { GameEvents.onEditorShipModified.Remove(OnCraftModified); if (tubeShown != null) Destroy(tubeShown); if (tubeIn != null) Destroy(tubeIn); }
        void Missing(string name) { state = KSP.Localization.Localizer.Format("#MSL_Perseverance_UI_missing_transform_1", name); }
        float Get(Joint j) { return j.kind == J_LIFT ? lift : j.kind == J_SHOULDER ? shoulder : elbow; }
        void Set(Joint j, float v) { if (j.kind == J_LIFT) lift = v; else if (j.kind == J_SHOULDER) shoulder = v; else elbow = v; }
        void Pose(Joint j)
        {
            if (j.slide)
            {
                j.t.localPosition = j.pos0 + j.axis * (j.cur * 1e-3f);
                if (bellows != null) bellows.localScale = Vector3.one + bellowsAxis * (Mathf.Max(bellowsLength + j.cur, 1f) / bellowsLength - 1f);
            }
            else j.t.localRotation = j.rot0 * Quaternion.AngleAxis(j.cur, j.axis);
        }
        float Violation()
        {
            float v = 0f;
            foreach (Point p in points)
            {
                Vector3 q = root.InverseTransformPoint(p.t.position);
                v += Mathf.Max(0f, p.lo.x - q.x) + Mathf.Max(0f, q.x - p.hi.x) + Mathf.Max(0f, p.lo.y - q.z) + Mathf.Max(0f, q.z - p.hi.y);
            }
            return v;
        }

        void CurrentPose(out float curL, out Vector2 curQ)
        {
            curL = lift; float sh = shoulder, el = elbow;
            foreach (Joint j in joints)
            {
                if (j.kind == J_LIFT) curL = j.cur;
                else if (j.kind == J_SHOULDER) sh = j.cur;
                else el = j.cur;
            }
            curQ = new Vector2(sh, el);
        }
        List<ShaStep> PlanFrom(List<ShaOpSpec> ops, bool fromHome)
        {
            if (fromHome) return planner.PlanSequence(ops, turnRate, liftRate);
            float curL; Vector2 curQ; CurrentPose(out curL, out curQ);
            return planner.PlanSequence(ops, turnRate, liftRate, curL, curQ);
        }
        List<ShaStep> BuildHomeSteps()
        {
            if (planner == null || !planner.stations.ContainsKey("home")) return null;
            List<ShaOpSpec> ops = new List<ShaOpSpec> { new ShaOpSpec("home", planner.stations["home"], 0f, 0f, ShaPlanner.PAYLOAD_EMPTY) };
            return PlanFrom(ops, false);
        }
        // ---- dynamic shortest-path sequence builders for ANY storage slot & seal dispenser
        List<ShaStep> BuildPrepSteps(int slotIdx, bool fromHome)
        {
            if (planner == null || slotIdx < 0 || slotIdx >= storageSlots.Count) return null;
            List<ShaOpSpec> ops = new List<ShaOpSpec>{
                new ShaOpSpec("stsa_take",storageSlots[slotIdx].px,planner.liftStation,1.2f,ShaPlanner.PAYLOAD_EMPTY),
                new ShaOpSpec("carousel_in",planner.stations["carousel"],planner.liftCarousel,1.5f,ShaPlanner.PAYLOAD_TUBE),
                new ShaOpSpec("glove_stow",storageSlots[slotIdx].px,planner.liftStation,1f,ShaPlanner.PAYLOAD_COVER),
                new ShaOpSpec("home",planner.stations["home"],0f,0f,ShaPlanner.PAYLOAD_EMPTY),
            };
            return PlanFrom(ops, fromHome);
        }
        List<ShaStep> BuildProcessSteps(int slotIdx, int dispIdx, bool fromHome)
        {
            if (planner == null || slotIdx < 0 || slotIdx >= storageSlots.Count || dispIdx < 0 || dispIdx >= dispensers.Count) return null;
            Vector2 slotPx = storageSlots[slotIdx].px;
            Vector2 dispPx = dispensers[dispIdx].px;
            Vector2 vsPx = planner.stations["vs"], visPx = planner.stations["vision"], sealPx = planner.stations["seal"];
            Vector2 cpl1 = planner.stations["cpl1"], cpl2 = planner.stations["cpl2"], bcPx = planner.stations["carousel"], homePx = planner.stations["home"];
            float ls = planner.liftStation, lp = planner.liftProcess, lsl = planner.liftSeal, lc = planner.liftCover, lbc = planner.liftCarousel;
            List<ShaOpSpec> ops = new List<ShaOpSpec>{
                new ShaOpSpec("vcover_off",vsPx,lc,1f,ShaPlanner.PAYLOAD_EMPTY),
                new ShaOpSpec("park",cpl1,lc,1f,ShaPlanner.PAYLOAD_COVER),
                new ShaOpSpec("dcover_off",dispPx,lc,1f,ShaPlanner.PAYLOAD_EMPTY),
                new ShaOpSpec("park2",cpl2,lc,1f,ShaPlanner.PAYLOAD_COVER),
                new ShaOpSpec("glove_take",slotPx,ls,1f,ShaPlanner.PAYLOAD_EMPTY),
                new ShaOpSpec("carousel",bcPx,lbc,1.5f,ShaPlanner.PAYLOAD_COVER),
                new ShaOpSpec("vision",visPx,lp,1.5f,ShaPlanner.PAYLOAD_TUBE),
                new ShaOpSpec("dvt",vsPx,lp,1.2f,ShaPlanner.PAYLOAD_TUBE),
                new ShaOpSpec("vision",visPx,lp,1.5f,ShaPlanner.PAYLOAD_TUBE),
                new ShaOpSpec("dispenser",dispPx,lp,1.2f,ShaPlanner.PAYLOAD_TUBE),
                new ShaOpSpec("vision",visPx,lp,1.5f,ShaPlanner.PAYLOAD_TUBE),
                new ShaOpSpec("seal",sealPx,lsl,3.2f,ShaPlanner.PAYLOAD_TUBE),
                new ShaOpSpec("vision",visPx,lp,1.5f,ShaPlanner.PAYLOAD_TUBE),
                new ShaOpSpec("stsa",slotPx,ls,1.2f,ShaPlanner.PAYLOAD_TUBE),
                new ShaOpSpec("unpark2",cpl2,lc,1f,ShaPlanner.PAYLOAD_EMPTY),
                new ShaOpSpec("dcover_on",dispPx,lc,1f,ShaPlanner.PAYLOAD_COVER),
                new ShaOpSpec("unpark",cpl1,lc,1f,ShaPlanner.PAYLOAD_EMPTY),
                new ShaOpSpec("vcover_on",vsPx,lc,1f,ShaPlanner.PAYLOAD_COVER),
                new ShaOpSpec("home",homePx,0f,0f,ShaPlanner.PAYLOAD_EMPTY),
            };
            return PlanFrom(ops, fromHome);
        }
        List<ShaStep> BuildDropSteps(int slotIdx)
        {
            if (planner == null || slotIdx < 0 || slotIdx >= storageSlots.Count) return null;
            float ls = planner.liftStation, lp = planner.liftProcess, lsl = planner.liftSeal;
            List<ShaOpSpec> ops = new List<ShaOpSpec>{
                new ShaOpSpec("stsa_take",storageSlots[slotIdx].px,ls,1.2f,ShaPlanner.PAYLOAD_EMPTY),
                new ShaOpSpec("vision",planner.stations["vision"],lp,1.5f,ShaPlanner.PAYLOAD_TUBE),
                new ShaOpSpec("release",planner.stations["seal"],lsl,1.5f,ShaPlanner.PAYLOAD_TUBE),
                new ShaOpSpec("dropoff",planner.stations["dropoff"],ls,1.2f,ShaPlanner.PAYLOAD_COVER),
                new ShaOpSpec("home",planner.stations["home"],0f,0f,ShaPlanner.PAYLOAD_EMPTY),
            };
            return PlanFrom(ops, false);
        }

        [KSPEvent(guiActive = true, guiActiveEditor = false, guiName = "#MSL_Perseverance_UI_Jettison_belly_pan", groupName = "sha", groupDisplayName = "#MSL_Perseverance_UI_grp_SHA", groupStartCollapsed = true)]
        public void JettisonPan()
        {
            if (!ready) return;
            JettisonPanNow();
            UpdateUI();
        }
        // Fire the pan's decoupler (flight only); false while it is still on afterwards.
        bool JettisonPanNow()
        {
            ModulePerseveranceBellyPan pan = RoverParts.Attached<ModulePerseveranceBellyPan>(Rover);
            if (pan == null) return true;
            if (!HighLogic.LoadedSceneIsFlight || vessel == null || vessel.packed) return false;
            pan.Decouple();
            return RoverParts.Attached<ModulePerseveranceBellyPan>(Rover) == null;
        }
        bool DemoBlocked
        {
            get
            {
                if (bitTube) return true;
                ModuleBitCarousel bc = Bc;
                if (bc != null && bc.BitOut >= 0) return true;
                ModulePerseveranceRig rig = Rig;
                return rig != null && rig.ArmBusy;
            }
        }
        [KSPEvent(guiActive = true, guiActiveEditor = true, guiName = "#MSL_Perseverance_UI_Stow_SHA", groupName = "sha", groupDisplayName = "#MSL_Perseverance_UI_grp_SHA", groupStartCollapsed = true)]
        public void StowArm()
        {
            if (stepIndex >= 0 || prepare != null) Stop();
            if (Home) { segActive = false; lift = 0f; shoulder = 0f; elbow = 0f; return; }
            List<ShaStep> s = BuildHomeSteps();
            if (s != null && s.Count > 0)
            {
                steps = s; running = "home"; held = 0f; begun = false; blocked = false;
                stepIndex = 0; Target(steps[0]); UpdateUI();
                return;
            }
            segActive = false; stowing = true; lift = 0f; shoulder = 0f; elbow = 0f; UpdateUI();
        }
        [KSPEvent(guiActive = true, guiActiveEditor = true, guiName = "#MSL_Perseverance_UI_Run_SHA_sequence", groupName = "sha", groupDisplayName = "#MSL_Perseverance_UI_grp_SHA", groupStartCollapsed = true)]
        public void RunSequence() { Start("demo"); }
        // the carousel is made ready for a sequence that reaches into it: doors released (the arm parked at home
        // first), the rotor turned so a coring bit faces the lower opening; the run stops if the carousel goes away
        IEnumerator Prepare()
        {
            ModuleBitCarousel bc = Bc;
            if (bc != null && !bc.DoorsOpen)
            {
                prepLabel = "home";
                if (!Home)
                {
                    List<ShaStep> homeSteps = BuildHomeSteps();
                    if (homeSteps != null && homeSteps.Count > 0)
                    {
                        for (int i = 0; i < homeSteps.Count; i++)
                        {
                            Target(homeSteps[i]);
                            while (segActive && !blocked) yield return null;
                            if (blocked) { PrepareFailed(); yield break; }
                        }
                    }
                    else { segActive = false; stowing = true; lift = 0f; shoulder = 0f; elbow = 0f; while (!Home) yield return null; }
                }
                prepLabel = "bc_doors";
                if (bc == null || !bc.DeployDoors()) { PrepareFailed(); yield break; }
            }
            if (bc != null && bc.DoorsMoving)
            {
                prepLabel = "bc_doors";
                while (bc != null && bc.DoorsMoving) yield return null;
            }
            prepLabel = "bc_tube";
            while (bc != null && bc.Turning) yield return null;
            if (bc == null || !bc.TurnCarousel("tube")) { PrepareFailed(); yield break; }
            while (bc != null && bc.Turning) yield return null;
            if (bc == null) { PrepareFailed(); yield break; }
            prepare = null; stepIndex = 0; held = 0f; Target(steps[0]);
            UpdateUI();
        }
        void PrepareFailed() { prepare = null; Stop(); UpdateUI(); }

        public bool StartSequence(string seq)
        {
            if (seq == "prep" && (emptyTubes <= 0 || bitTube)) return false;
            if (seq == "drop" && sealedTubes.Count == 0) return false;
            return Start(seq);
        }
        // the drill has just cored into the bit's tube: record it at once (persistent), so a failed or aborted
        // present / bit return keeps the core in the bit and the next Core Sample processes it instead of coring again
        public void SetFilled(string body, string biome)
        {
            if (!bitTube || BitFilled || string.IsNullOrEmpty(body)) return;
            filledBody = body; filledBiome = biome ?? ""; filledUT = Planetarium.GetUniversalTime();
        }
        public bool StartProcess() { return Start("process"); }
        internal void AbortProcess() { if (running == "process" && Busy) Stop(); }
        bool Start(string seq)
        {
            if (!ready || Busy || sealing != null) return false;
            if (seq == "process" && !BitFilled) return false;
            if (HighLogic.LoadedSceneIsFlight && vessel != null && vessel.packed) return false;
            if (seq == "demo" && DemoBlocked) return false;
            ModuleBitCarousel bcCheck = seq != "drop" ? Bc : null;
            bool needHomeFirst = bcCheck != null && bcCheck.HasCarousel && !bcCheck.DoorsOpen && !Home;
            List<ShaStep> s = null;
            runSlot = -1; runDisp = ActiveDispenserIndex();
            if (planner != null && storageSlots.Count > 0)
            {
                if (seq == "prep")
                {
                    runSlot = NextUnusedSlot();
                    if (runSlot >= 0) s = BuildPrepSteps(runSlot, needHomeFirst);
                }
                else if (seq == "process")
                {
                    runSlot = (activeSlot >= 0 && activeSlot < storageSlots.Count) ? activeSlot : NextUnusedSlot();
                    if (runSlot >= 0) s = BuildProcessSteps(runSlot, runDisp, needHomeFirst);
                }
                else if (seq == "drop")
                {
                    runSlot = (sealedTubes.Count > 0 && sealedTubes[0].slot >= 0 && sealedTubes[0].slot < storageSlots.Count) ? sealedTubes[0].slot : -1;
                    if (runSlot < 0)   // the oldest tube lost its slot: the first sealed one, never an unused tube's
                    {
                        for (int i = 0; i < storageSlots.Count && runSlot < 0; i++) if (storageSlots[i].state == SLOT_SEALED) runSlot = i;
                        if (runSlot < 0) return false;
                        sealedTubes[0].slot = runSlot;
                    }
                    s = BuildDropSteps(runSlot);
                }
                else if (seq == "demo")
                {
                    // each demo run uses the next storage slot and the next seal dispenser
                    runSlot = DemoSlot(); runDisp = dispensers.Count > 0 ? (int)Mathf.Repeat(demoCursor, dispensers.Count) : 0;
                    List<ShaStep> p1 = BuildPrepSteps(runSlot, needHomeFirst);
                    List<ShaStep> p2 = BuildProcessSteps(runSlot, runDisp, true);
                    if (p1 != null && p2 != null) { s = new List<ShaStep>(p1); s.AddRange(p2); }
                }
            }
            if (s == null || s.Count == 0) return false;
            bool reaches = s.Exists(x => x.label.StartsWith("carousel"));
            ModuleBitCarousel bc = reaches ? Bc : null;
            if (reaches && bc == null)
            {
                ScreenMessages.PostScreenMessage(MSL.Localization.Text.Get("#MSL_Perseverance_UI_no_carousel"), 4f);
                return false;
            }
            if (!JettisonPanNow())   // the editor: take the pan part off the belly first
            {
                ScreenMessages.PostScreenMessage(MSL.Localization.Text.Get("#MSL_Perseverance_UI_SHA_locked"), 4f);
                return false;
            }
            if (seq == "drop") LastDropped = null;
            steps = s; running = seq; held = 0f; begun = false; blocked = false; Failed = false; sealComplete = false; carryingGlove = false;
            if (bc != null && bc.HasCarousel && (!bc.DoorsOpen || bc.DoorsMoving || bc.BcSlot != "tube" || bc.Turning))
            {
                stepIndex = -1; prepare = StartCoroutine(Prepare());
            }
            else { stepIndex = 0; Target(steps[0]); }
            if (seq == "demo") demoCursor++;   // only a run that started: a failed plan retries the same slot and dispenser
            UpdateUI();
            return true;
        }
        void Target(ShaStep s)
        {
            seg0[J_LIFT] = lift; seg0[J_SHOULDER] = shoulder; seg0[J_ELBOW] = elbow;
            foreach (Joint j in joints) seg0[j.kind] = j.cur;
            seg1[J_LIFT] = lift = s.lift; seg1[J_SHOULDER] = shoulder = s.shoulder; seg1[J_ELBOW] = elbow = s.elbow;
            segTime = 0f;
            for (int k = 0; k < 3; k++) segTime = Mathf.Max(segTime, Mathf.Abs(seg1[k] - seg0[k]) / Mathf.Max(k == J_LIFT ? liftRate : turnRate, 1e-3f));
            segElapsed = 0f; segActive = true;
        }
        void RestoreCovers()
        {
            foreach (Cover c in covers)
            {
                if (c.t == null || c.homeParent == null) continue;
                c.t.SetParent(c.homeParent, false); c.t.localPosition = c.homePos; c.t.localRotation = c.homeRot; c.held = c.parked = false;
            }
        }
        void Stop()
        {
            if (prepare != null) { StopCoroutine(prepare); prepare = null; }
            if (releasing != null) { StopCoroutine(releasing); releasing = null; }
            if (sealing != null) { StopCoroutine(sealing); sealing = null; }
            if (running == "drop" || running == "process" || running == "demo")
            {
                gripWant = ramWant = 0f;
                foreach (Joint j in joints) Set(j, j.cur);
            }
            stepIndex = -1; segActive = false; Failed = true; ShowTube(false);
            RestoreTubeIn(); RestoreCovers(); SyncStorageVisuals();
            if (PanOn) stowing = true;
        }
        void AnimateSeal(float dt)
        {
            if (grip == null) return;
            if (gripCur != gripWant) { gripCur = Mathf.MoveTowards(gripCur, gripWant, gripRate * dt); grip.localRotation = gripRot0 * Quaternion.AngleAxis(gripCur, gripAxis); }
            if (ramCur != ramWant) { ramCur = Mathf.MoveTowards(ramCur, ramWant, ramRate * dt); ram.localPosition = ramPos0 + ramAxis * (ramCur * 1e-3f); }
        }
        IEnumerator SealCycle()
        {
            gripWant = gripMax; while (gripCur != gripWant) yield return null;
            ramWant = ramMax; while (ramCur != ramWant) yield return null;
            ramWant = 0f; while (ramCur != ramWant) yield return null;
            gripWant = 0f; while (gripCur != 0f) yield return null;
            sealing = null;
        }
        IEnumerator Release(Tube t, int slot)
        {
            yield return null; // let Act finish before a failed spawn can stop the sequence
            if (grip != null)
            {
                gripWant = gripMin;
                while (Mathf.Abs(gripCur - gripMin) > Mathf.Abs(gripMin) * .5f) yield return null;
            }
            while (HighLogic.LoadedSceneIsFlight && vessel != null && vessel.packed) yield return null;
            ScienceData record = null;
            string title = null;
            try { LastDropped = SpawnTube(t, out record, out title); }
            catch (System.Exception e) { Debug.LogWarning("[MSL] sample tube spawn failed: " + e); }
            if (LastDropped == null)
            {
                releasing = null;
                Stop();
                yield break;
            }
            // Commit in the same frame as AddVessel, before any visual or science follow-up.
            sealedTubes.Remove(t);
            droppedTubes++;
            if (slot >= 0 && slot < storageSlots.Count) { storageSlots[slot].state = SLOT_DROPPED; lastDroppedGloveSlot = slot; SaveSlotStates(); }
            ShowTube(false);
            StartCoroutine(FillTube(LastDropped, t, record));
            ScreenMessages.PostScreenMessage(KSP.Localization.Localizer.Format("#MSL_Perseverance_UI_tube_dropped", title), 5f);
            if (grip != null)
            {
                while (gripCur != gripMin) yield return null;
                gripWant = 0f; while (gripCur != 0f) yield return null;
            }
            releasing = null;
        }
        void Begin(string label)
        {
            if (label == "carousel") TubeOutOfBit();
            if (grip == null) return;
            if (label == "seal" && sealing == null) sealing = StartCoroutine(SealCycle());
            else if (label == "release" && running == "drop") gripWant = gripMax;
        }
        void Act(string label)
        {
            bool demo = running == "demo";
            Transform ee = part.FindModelTransform(tubeFrame);
            switch (label)
            {
                case "stsa_take":
                    // the plunger locks into the glove and draws glove + tube out of the sheath together
                    if (HasSlot(runSlot)) CarrySlot(runSlot, true); else ShowTube(true);
                    break;
                case "carousel_in":
                    // the tube goes up into the coring bit; the glove stays on the end effector
                    SetSlotTube(runSlot, false); TubeIntoBit(false); ShowTube(false);
                    if (!demo && running == "prep")
                    {
                        if (runSlot >= 0 && runSlot < storageSlots.Count)
                        {
                            storageSlots[runSlot].state = SLOT_OUT;
                            activeSlot = runSlot;
                            SaveSlotStates();
                        }
                        else emptyTubes--;
                        bitTube = true;
                    }
                    break;
                case "glove_stow":
                    SeatSlot(runSlot, false);
                    break;
                case "glove_take":
                    CarrySlot(runSlot, false);
                    break;
                case "carousel":
                    // the glove takes the filled tube back out of the bit
                    DropTubeIn();
                    if (HasSlot(runSlot)) CarrySlot(runSlot, true); else ShowTube(true);
                    break;
                case "seal":
                    sealComplete = true;
                    break;
                case "stsa":
                    ShowTube(false);
                    if (HasSlot(runSlot)) SeatSlot(runSlot, true);
                    if (running == "process" && sealComplete && BitFilled)
                    {
                        sealedTubes.Add(new Tube { slot = runSlot, body = filledBody, biome = filledBiome, ut = filledUT });
                        if (runSlot >= 0 && runSlot < storageSlots.Count) storageSlots[runSlot].state = SLOT_SEALED;
                        sealsUsed++; activeSlot = -1; bitTube = false; filledBody = ""; filledBiome = ""; filledUT = 0;
                        SaveSlotStates();
                    }
                    RestoreTubeIn();
                    break;
                case "release":
                    if (!demo && running == "drop" && sealedTubes.Count > 0)
                    {
                        // only hands the tube over: the arm is still right under it, so the gripper holds it until
                        // the arm has taken the empty glove to the drop-off station
                        SetSlotTube(runSlot, false); ShowTube(true);
                        if (grip != null && tubeShown != null) tubeShown.transform.SetParent(grip, true);
                    }
                    else ShowTube(false);
                    break;
                case "dropoff":
                    if (carryingGlove && HasSlot(runSlot) && planner != null)
                    {
                        // seat the detached glove in the gold drop-off bore; the previous one is no longer shown
                        if (lastDroppedGloveSlot >= 0 && lastDroppedGloveSlot != runSlot && HasSlot(lastDroppedGloveSlot))
                            storageSlots[lastDroppedGloveSlot].t.gameObject.SetActive(false);
                        StorageSlot sl = storageSlots[runSlot];
                        sl.t.SetParent(sl.homeParent, false); sl.t.localPosition = planner.dropoffPos; sl.t.localRotation = sl.homeRot;
                        sl.t.gameObject.SetActive(true); SetSlotTube(runSlot, false);
                        carryingGlove = false;
                    }
                    if (running == "drop" && sealedTubes.Count > 0) releasing = StartCoroutine(Release(sealedTubes[0], runSlot));
                    break;
            }
            foreach (Cover c in covers)
            {
                if (c.t == null) continue;
                if (c.dispenser >= 0 && c.dispenser != runDisp) continue;
                if (label == c.off && ee != null) { c.t.SetParent(ee, true); c.held = true; c.parked = false; }
                else if (label == c.park && c.held && c.homeParent != null) { c.t.SetParent(c.homeParent, false); c.t.localPosition = c.parkPos; c.t.localRotation = c.homeRot; c.held = false; c.parked = true; }
                else if (label == c.unpark && c.parked && ee != null) { c.t.SetParent(ee, true); c.held = true; c.parked = false; }
                else if (label == c.on && c.homeParent != null) { c.t.SetParent(c.homeParent, false); c.t.localPosition = c.homePos; c.t.localRotation = c.homeRot; c.held = false; c.parked = false; }
            }
        }
        GameObject TubeModel()
        {
            GameObject g = GameDatabase.Instance.GetModel(tubeModel);
            if (g != null) foreach (Collider c in g.GetComponentsInChildren<Collider>(true)) Destroy(c);
            return g;
        }
        // the coring bit the tube goes into, on the carousel part (null: no carousel, or no coring bit there)
        Transform CoreBit(out Vector3 axis, out bool held)
        {
            ModuleBitCarousel bc = Bc; axis = Vector3.forward; held = false;
            return bc == null ? null : bc.CoreBit(out axis, out held);
        }
        void TubeIntoBit(bool home)
        {
            Vector3 axis; bool held; Transform b = CoreBit(out axis, out held);
            if (b == null) return;
            if (tubeIn == null) tubeIn = TubeModel();
            if (tubeIn == null) return;
            tubeIn.transform.SetParent(b, false); tubeIn.transform.localScale = Vector3.one; tubeIn.SetActive(true);
            HandPose(b, axis, held);
            tubeInT = home ? 1f : 0f; tubeInWant = 1f; PoseTubeIn(axis);
        }
        void TubeOutOfBit()
        {
            Vector3 axis; bool held; Transform b = CoreBit(out axis, out held);
            if (tubeIn == null || b == null) return;
            HandPose(b, axis, held); tubeInWant = 0f;
        }
        void RestoreTubeIn()
        {
            if (!bitTube) DropTubeIn();
            else if (tubeIn == null) TubeIntoBit(true);
            else tubeInWant = 1f;
        }
        void DropTubeIn() { if (tubeIn != null) Destroy(tubeIn); tubeIn = null; }
        float TubeDepth { get { ModuleBitCarousel bc = Bc; return bc == null ? .107f : bc.TubeDepth; } }
        void HandPose(Transform b, Vector3 axis, bool held)
        {
            Transform ee = part.FindModelTransform(tubeFrame);
            tubeIn0R = Quaternion.FromToRotation(Vector3.up, axis); tubeIn0 = axis * (TubeDepth * .5f);
            if (ee == null || held) return;
            Vector3 p = b.InverseTransformPoint(ee.TransformPoint(MSL.Modules.Vec(tubeOffset)));
            if ((p - axis * Vector3.Dot(p, axis)).magnitude < .03f) tubeIn0 = p;
        }
        void PoseTubeIn(Vector3 axis)
        {
            tubeIn.transform.localPosition = Vector3.Lerp(tubeIn0, axis * TubeDepth, Mathf.SmoothStep(0f, 1f, tubeInT));
            tubeIn.transform.localRotation = tubeIn0R;
        }
        void AnimateTubeIn(float dt)
        {
            if (tubeIn == null || tubeInT == tubeInWant) return;
            Vector3 axis; bool held; if (CoreBit(out axis, out held) == null) return;
            tubeInT = Mathf.MoveTowards(tubeInT, tubeInWant, dt / Mathf.Max(tubeSlide, .05f)); PoseTubeIn(axis);
        }
        void ShowTube(bool on)
        {
            if (!on && tubeShown == null) return;
            Transform ee = part.FindModelTransform(tubeFrame);
            if (on && tubeShown == null && (ee == null || (tubeShown = TubeModel()) == null)) return;
            if (tubeShown != null)
            {
                if (!on || tubeShown.transform.parent != ee)
                {
                    tubeShown.transform.SetParent(ee, false);
                    tubeShown.transform.localPosition = MSL.Modules.Vec(tubeOffset); tubeShown.transform.localRotation = Quaternion.identity; tubeShown.transform.localScale = Vector3.one;
                }
                tubeShown.SetActive(on);
            }
        }

        Vessel SpawnTube(Tube t, out ScienceData record, out string title)
        {
            record = null; title = null;
            if (!HighLogic.LoadedSceneIsFlight || vessel == null || HighLogic.CurrentGame == null) return null;
            AvailablePart ap = PartLoader.getPartInfoByName(tubePart.Replace('_', '.'));
            Transform ee = part.FindModelTransform(tubeFrame);
            if (ap == null || ap.partPrefab == null || ee == null || root == null || ap.partPrefab.FindModuleImplementing<ModuleSampleTube>() == null)
            { Debug.LogWarning("[MSL] sample tube part, module or frame missing: " + tubePart); return null; }
            Vector3 q = root.InverseTransformPoint((grip != null ? grip : ee).position);
            Vector3 pos = root.TransformPoint(new Vector3(q.x, dropHeight, q.z));
            Quaternion rot = root.rotation;
            CelestialBody b = vessel.mainBody;
            uint id = ShipConstruction.GetUniqueFlightID(HighLogic.CurrentGame.flightState);
            ConfigNode pn = ProtoVessel.CreatePartNode(ap.name, id, null);
            // KSP 1.12 CreatePartNode only copies resources. Persist the sample before the vessel loads.
            ConfigNode sample = pn.AddNode("MODULE");
            sample.AddValue("name", "ModuleSampleTube");
            sample.AddValue("body", t.body); sample.AddValue("biome", t.biome);
            sample.AddValue("sealedUT", t.ut.ToString("R", CultureInfo.InvariantCulture));
            record = TubeData(t, id);
            if (record == null && ResearchAndDevelopment.Instance != null) return null;
            if (record != null)
            {
                if (ap.partPrefab.FindModuleImplementing<ModuleScienceContainer>() == null) return null;
                ConfigNode container = pn.AddNode("MODULE");
                container.AddValue("name", "ModuleScienceContainer");
                record.Save(container.AddNode("ScienceData"));
            }
            title = KSP.Localization.Localizer.Format("#MSL_Perseverance_UI_tube_vessel", droppedTubes + 1, ScienceUtil.GetBiomedisplayName(FlightGlobals.GetBodyByName(t.body) ?? b, t.biome));
            ConfigNode vn = ProtoVessel.CreateVesselNode(title, VesselType.DroppedPart, new Orbit(vessel.orbit), 0, new[] { pn },
                ProtoVessel.CreateDiscoveryNode(DiscoveryLevels.Owned, UntrackedObjectClass.A, double.PositiveInfinity, double.PositiveInfinity));
            Vector3d wp = pos;
            vn.SetValue("sit", "LANDED", true); vn.SetValue("landed", "True", true); vn.SetValue("splashed", "False", true);
            vn.SetValue("lat", b.GetLatitude(wp, false).ToString("R", CultureInfo.InvariantCulture), true);
            vn.SetValue("lon", b.GetLongitude(wp, false).ToString("R", CultureInfo.InvariantCulture), true);
            vn.SetValue("alt", b.GetAltitude(wp).ToString("R", CultureInfo.InvariantCulture), true);
            vn.SetValue("rot", KSPUtil.WriteQuaternion(Quaternion.Inverse(b.bodyTransform.rotation) * rot), true);
            vn.SetValue("prst", "False", true);
            ProtoVessel pv = HighLogic.CurrentGame.AddVessel(vn);
            return pv != null ? pv.vesselRef : null;
        }
        IEnumerator FillTube(Vessel v, Tube t, ScienceData record)
        {
            for (int i = 0; i < 600 && v != null && (!v.loaded || v.parts.Count == 0); i++) yield return null;
            if (v == null || !v.loaded) { Debug.LogWarning("[MSL] dropped sample tube did not load"); yield break; }
            foreach (ModuleSampleTube m in v.FindPartModulesImplementing<ModuleSampleTube>()) m.SetSample(t.body, t.biome, t.ut);
            if (record != null) foreach (ModuleScienceContainer c in v.FindPartModulesImplementing<ModuleScienceContainer>()) { if (c.GetData().Length == 0) c.AddData(record); break; }
        }
        static ScienceData TubeData(Tube t, uint container)
        {
            if (ResearchAndDevelopment.Instance == null) return null;
            ScienceExperiment e = ResearchAndDevelopment.GetExperiment("MSL_SampleTube");
            CelestialBody b = FlightGlobals.GetBodyByName(t.body);
            if (e == null || b == null) return null;
            ScienceSubject s = ResearchAndDevelopment.GetExperimentSubject(e, ExperimentSituations.SrfLanded, b, t.biome, ScienceUtil.GetBiomedisplayName(b, t.biome));
            return new ScienceData(e.baseValue * e.dataScale, 1f, 0f, 0f, s.id, s.title, false, container, "");
        }

        // what the PAW shows was last built from (uiFlags -1: never): Update calls UpdateUI every frame, and the
        // event lookups and string formatting below only run when one of these changed
        int uiFlags = -1, uiEmpty, uiSealed, uiDropped;
        string uiStation;
        void UpdateUI() { UpdateUI(PanOn); }
        void UpdateUI(bool pan)
        {
            bool free = !pan && !stowing, run = stepIndex >= 0 || prepare != null, demoBlocked = DemoBlocked;
            bool editor = HighLogic.LoadedSceneIsEditor;
            string station = stepIndex >= 0 ? steps[stepIndex].label : prepare != null ? prepLabel : null;
            int flags = (pan ? 1 : 0) | (stowing ? 2 : 0) | (run ? 4 : 0) | (editor ? 8 : 0) | (blocked ? 16 : 0) | (demoBlocked ? 32 : 0);
            if (flags == uiFlags && emptyTubes == uiEmpty && sealedTubes.Count == uiSealed && droppedTubes == uiDropped && station == uiStation) return;
            uiFlags = flags; uiEmpty = emptyTubes; uiSealed = sealedTubes.Count; uiDropped = droppedTubes; uiStation = station;
            foreach (string f in fieldOf.Values) { Fields[f].guiActive = free && !run; Fields[f].guiActiveEditor = free && !run; }
            Events["JettisonPan"].active = pan && !editor && !run;
            Events["StowArm"].active = free;
            // in flight the run jettisons the pan first (as the flight rover did before its first sample)
            Events["RunSequence"].active = (free || pan && !editor && !stowing) && !run && !demoBlocked && planner != null;
            if (run)
                state = string.Format(MSL.Localization.Text.Pattern("#MSL_Perseverance_UI_SHA_running"), Station);
            else state = MSL.Localization.Text.Get(!free ? "#MSL_Perseverance_UI_SHA_locked" : blocked ? "#MSL_Perseverance_UI_SHA_blocked" : "#MSL_Perseverance_UI_SHA_free");
            tubeInfo = string.Format(MSL.Localization.Text.Pattern("#MSL_Perseverance_UI_SHA_tube_count"), Mathf.Max(0, emptyTubes), sealedTubes.Count, droppedTubes);
        }

        public void Update()
        {
            if (!ready || HighLogic.LoadedSceneIsFlight && vessel != null && vessel.packed) return;
            float dt = Time.deltaTime;
            if (wantTubeIn) { ModuleBitCarousel bc = Bc; if (bc != null && bc.Ready) { wantTubeIn = false; if (bitTube && tubeIn == null) TubeIntoBit(true); } }
            AnimateSeal(dt); AnimateTubeIn(dt);
            bool pan = PanOn;   // only events take the pan off, never this frame's step
            if (stepIndex < 0 && !stowing && pan) { UpdateUI(pan); return; }
            if (stowing) { segActive = false; lift = 0f; shoulder = 0f; elbow = 0f; }
            bool stopped = false, moved = false, home = true;
            if (segActive && !stowing)
            {
                // Coordinated linear joint interpolation: zero dogleg kinks, exact minimum Chebyshev travel time!
                segElapsed += dt;
                float u = segTime > 1e-5f ? Mathf.Clamp01(segElapsed / segTime) : 1f;
                float before = Violation();
                for (int i = 0; i < joints.Count; i++)
                {
                    Joint j = joints[i]; jointPrev[i] = j.cur;
                    j.cur = Mathf.Clamp(Mathf.Lerp(seg0[j.kind], seg1[j.kind], u), j.lo, j.hi);
                    Pose(j);
                    if (j.cur != 0f) home = false;
                }
                if (Violation() > before + 1e-4f)
                {
                    for (int i = 0; i < joints.Count; i++) { joints[i].cur = jointPrev[i]; Pose(joints[i]); }
                    stopped = true;
                }
                else if (u < 1f) moved = true;
                else segActive = false;
            }
            else
            {
                foreach (Joint j in joints)
                {
                    float target = Mathf.Clamp(Get(j), j.lo, j.hi);
                    if (j.cur != target)
                    {
                        float prev = j.cur, before = j.slide || stowing ? 0f : Violation();
                        j.cur = Mathf.MoveTowards(j.cur, target, (j.slide ? liftRate : turnRate) * dt);
                        Pose(j);
                        if (!j.slide && !stowing && Violation() > before + 1e-5f)
                        {
                            j.cur = prev; Pose(j); Set(j, prev); stopped = true;
                        }
                        else moved = true;
                    }
                    if (j.cur != 0f) home = false;
                }
            }
            if (stowing && home) stowing = false;
            if (stopped) blocked = true;
            else if (moved) blocked = false;
            if (stepIndex >= 0)
            {
                if (stopped || stowing) Stop();
                else if (!moved && releasing == null)
                {
                    ShaStep cur = steps[stepIndex];
                    if (!begun) { begun = true; if (cur.hold > 0f) Begin(cur.label); }
                    if ((held += dt) >= cur.hold && sealing == null)
                    {
                        held = 0f; begun = false;
                        if (cur.hold > 0f) Act(cur.label);
                        if (++stepIndex >= steps.Count)
                        {
                            if (running == "process" && BitFilled) { Stop(); UpdateUI(pan); return; }
                            bool wasDemo = (running == "demo");
                            stepIndex = -1; running = ""; segActive = false;
                            if (wasDemo) { RestoreCovers(); SyncStorageVisuals(); }
                        }
                        else Target(steps[stepIndex]);
                    }
                }
            }
            else if (prepare != null && stopped) Stop();
            UpdateUI(pan);
        }
    }
}
