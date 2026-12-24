// Perseverance bit carousel, in the rover body's front: its one-time spring doors, the docking ring the
// corer seats in, and the rotor with the bits in its holders. The rover rig (ModulePerseveranceRig) docks the corer at the
// upper door and swaps bits there; the sample handling arm (ModuleSampleHandling, on the ACA part) puts an empty tube
// into a coring bit through the lower door and takes it back out.
// The two find each other through the rover: modules on the rover part or on any of its child parts (RoverParts).
// (The carousel was a part of its own for a while; since 2026-11-29 the module sits on the rover body again.)
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
namespace MSLPerseverance
{
    // The rover part (the one with the rig) of a part on it, and the modules on the rover or on its child parts.
    static class RoverParts
    {
        public static Part Rover(Part p)
        {
            for (int i = 0; i < 2 && p != null; i++, p = p.parent) if (p.FindModuleImplementing<ModulePerseveranceRig>() != null) return p;
            return null;
        }
        public static T Find<T>(Part rover) where T : PartModule
        {
            if (rover == null) return null;
            T m = rover.FindModuleImplementing<T>();
            if (m != null) return m;
            foreach (Part c in rover.children) { m = c.FindModuleImplementing<T>(); if (m != null) return m; }
            return null;
        }
        // The one mounted on the rover and not jettisoned, else null.
        public static T Attached<T>(Part rover) where T : ModuleDecouple
        {
            if (rover == null) return null;
            foreach (Part c in rover.children)
            {
                T m = c.FindModuleImplementing<T>();
                if (m != null && !m.isDecoupled) return m;
            }
            return null;
        }
    }
    // A module on the same rover, cached while it stays there; looked up again at most twice a second while missing.
    class Sibling<T> where T : PartModule
    {
        T m; float next;
        public T Get(Part self)
        {
            if (m != null)
            {
                Part a = m.part;
                if (a != null && (a == self || a.parent == self || self.parent != null && (a == self.parent || a.parent == self.parent))) return m;
            }
            m = null;
            if (Time.unscaledTime < next) return null;
            next = Time.unscaledTime + .5f;
            m = RoverParts.Find<T>(RoverParts.Rover(self));
            return m;
        }
        public void Reset() { m = null; next = 0f; }
    }

    public class ModuleBitCarousel : PartModule
    {
        [KSPField] public float rotorTime = 5f;                   // s for the rotor to bring a bit to an opening without a ROTOR frame [GAME] (estimated)
        [KSPField(isPersistant = true)] public bool bcDoors = false; // the one-time doors are released
        [KSPField(isPersistant = true)] public string bcSlot = "tube"; // rotor: tube, core / abrade, manual
        [KSPField(isPersistant = true)] public float rotorAngle = 0f;   // deg, BC_Rotor turn
        [KSPField(isPersistant = true)] public int bitOut = -1;         // rotor slot whose bit is in the arm's chuck (-1: none)
        [KSPField(guiActive = true, guiActiveEditor = false, guiName = "#MSL_Perseverance_UI_SHA_bc", groupName = "bc", groupDisplayName = "#MSL_Perseverance_UI_SHA_bc", groupStartCollapsed = false)] public string bcInfo = "";

        class Bit { public int slot; public string kind; public Transform t; public Vector3 pos0, axis, tangs; public Quaternion rot0; public float length; }
        class Door { public Transform t; public Vector3 axis; public Quaternion rot0; public float open, start, time; }
        const float SETTLE = .5f;
        readonly List<Door> doors = new List<Door>();
        readonly List<Bit> bits = new List<Bit>();
        float doorT = -1f;
        float rotorT = -1f; string rotorTo = "tube";
        Transform dock; Vector3 dockAxis; Quaternion dockRot0; float dockTurn, dockCur, dockWant; bool docked;
        Transform rotor; Vector3 rotorAxis; Quaternion rotorRot0; float rotorStep = 36f, rotorRate = 30f, rotorWant;
        int slotUpper, slotLower = 5, coreSlot = 5, abradeSlot = 7;
        float tubeDepth = .107f;
        bool ready, preview;
        readonly Sibling<ModuleSampleHandling> shaRef = new Sibling<ModuleSampleHandling>();
        ModuleSampleHandling Sha { get { return shaRef.Get(part); } }

        public bool Ready { get { return ready; } }
        public bool HasCarousel { get { return doors.Count > 0; } }
        public bool DoorsOpen { get { return bcDoors || doors.Count == 0; } }
        public bool CarouselBusy { get { return doorT >= 0f || rotorT >= 0f; } }
        public bool DoorsMoving { get { return doorT >= 0f; } }
        public bool Turning { get { return rotorT >= 0f; } }
        public string BcSlot { get { return bcSlot; } }
        // Hotspot 15: the rig's wait loops read this every render frame; the text only changes with
        // the door / rotor state, so cache it per state instead of concatenating and looking it up
        // (and formatting) each time.
        string stationCacheKey, stationCacheText;
        public string CarouselStation
        {
            get
            {
                string key = doorT >= 0f ? "doors" : rotorT >= 0f ? rotorTo : bcSlot;
                if (key != stationCacheKey)
                {
                    stationCacheKey = key;
                    stationCacheText = MSL.Localization.Text.Get(key == "doors" ? "#MSL_Perseverance_UI_SHA_at_bc_doors" : "#MSL_Perseverance_UI_SHA_at_bc_" + key);
                }
                return stationCacheText;
            }
        }
        // the tube's centre past the drive end of a coring bit when it is home
        public float TubeDepth { get { return tubeDepth; } }
        static float Wrap(float a) { return Mathf.Repeat(a + 180f, 360f) - 180f; }
        float AngleFor(string slot)
        {
            if (slot == "core") return Wrap((slotUpper - coreSlot) * rotorStep);
            if (slot == "abrade") return Wrap((slotUpper - abradeSlot) * rotorStep);
            return Wrap((slotLower - coreSlot) * rotorStep);
        }
        string NameFor(float angle)
        {
            foreach (string n in new[] { "tube", "core", "abrade" }) if (Mathf.Abs(Mathf.DeltaAngle(angle, AngleFor(n))) < .5f) return n;
            return "manual";
        }
        int UpperSlot(float angle) { int n = Mathf.Max(1, Mathf.RoundToInt(360f / rotorStep)); return (int)Mathf.Repeat(Mathf.RoundToInt(slotUpper - angle / rotorStep), n); }
        void PoseRotor() { if (rotor != null) rotor.localRotation = rotorRot0 * Quaternion.AngleAxis(rotorAngle, rotorAxis); }
        Bit BitIn(int slot) { foreach (Bit b in bits) if (b.slot == slot) return b; return null; }
        public int BitOut { get { return bitOut; } }
        public int SlotOf(string slot) { return slot == "abrade" ? abradeSlot : coreSlot; }
        public string NameOfSlot(int slot) { return slot == abradeSlot && slot != coreSlot ? "abrade" : "core"; }
        public bool Docked { get { return docked; } }
        public bool DockMoving { get { return dock != null && dockCur != dockWant; } }
        public int UpperBit { get { return rotor == null || rotorT >= 0f ? -1 : UpperSlot(rotorAngle); } }
        public Transform BitFrame(int slot) { Bit b = BitIn(slot); return b == null ? null : b.t; }
        public Vector3 BitAxis(int slot) { Bit b = BitIn(slot); return b == null ? Vector3.forward : b.axis; }
        public float BitLength(int slot) { Bit b = BitIn(slot); return b == null ? 0f : b.length; }
        public Vector3 BitTangs(int slot) { Bit b = BitIn(slot); return b == null ? Vector3.zero : b.tangs; }
        // the coring bit the SHA's tube goes into: its frame (null: none), axis (drive end to tip), and whether the arm holds it
        public Transform CoreBit(out Vector3 axis, out bool held)
        {
            Bit b = BitIn(coreSlot);
            axis = b == null ? Vector3.forward : b.axis; held = b != null && bitOut == b.slot;
            return b == null ? null : b.t;
        }
        public bool HolderPose(int slot, out Vector3 pos, out Quaternion rot)
        {
            Bit b = BitIn(slot); pos = Vector3.zero; rot = Quaternion.identity;
            if (b == null || b.t == null || rotor == null) return false;
            pos = rotor.TransformPoint(b.pos0); rot = rotor.rotation * b.rot0; return true;
        }
        public void BitTaken(int slot) { bitOut = slot; UpdateUI(); }
        public void BitReturned(int slot)
        {
            Bit b = BitIn(slot);
            if (b != null && b.t != null && rotor != null) { b.t.SetParent(rotor, false); b.t.localPosition = b.pos0; b.t.localRotation = b.rot0; }
            if (bitOut == slot) bitOut = -1;
            UpdateUI();
        }
        string BcText(string slot, float angle)
        {
            if (slot == "manual") return string.Format(MSL.Localization.Text.Pattern("#MSL_Perseverance_UI_bc_slot"), UpperSlot(angle));
            return MSL.Localization.Text.Get("#MSL_Perseverance_UI_bc_" + slot);
        }


        public override void OnStart(StartState st)
        {
            base.OnStart(st);
            ConfigNode config = null;
            foreach (ConfigNode m in part.partInfo.partConfig.GetNodes("MODULE"))
                if (m.GetValue("name") == "ModuleBitCarousel") config = m;
            if (config == null) return;
            foreach (ConfigNode n in config.GetNodes("DOOR"))
            {
                Door d = new Door
                {
                    t = part.FindModelTransform(n.GetValue("name")), axis = MSL.Modules.Vec(n.GetValue("axis")), open = MSL.Modules.Number(n.GetValue("open")),
                    start = MSL.Modules.Number(n.GetValue("start")), time = Mathf.Max(MSL.Modules.Number(n.GetValue("time")), .01f)
                };
                if (d.t == null) { Missing(n.GetValue("name")); return; }
                d.rot0 = d.t.localRotation; doors.Add(d);
            }
            ConfigNode dn = config.GetNode("DOCK");
            if (dn != null)
            {
                dock = part.FindModelTransform(dn.GetValue("name"));
                if (dock == null) { Missing(dn.GetValue("name")); return; }
                dockAxis = MSL.Modules.Vec(dn.GetValue("axis")); dockRot0 = dock.localRotation; dockTurn = MSL.Modules.Number(dn.GetValue("turn"));
            }
            ConfigNode rn = config.GetNode("ROTOR");
            if (rn != null)
            {
                rotor = part.FindModelTransform(rn.GetValue("name"));
                if (rotor == null) { Missing(rn.GetValue("name")); return; }
                rotorAxis = MSL.Modules.Vec(rn.GetValue("axis")); rotorRot0 = rotor.localRotation;
                rotorStep = MSL.Modules.Number(rn.GetValue("step")); rotorRate = MSL.Modules.Number(rn.GetValue("rate"));
                slotUpper = int.Parse(rn.GetValue("upper"), CultureInfo.InvariantCulture); slotLower = int.Parse(rn.GetValue("lower"), CultureInfo.InvariantCulture);
                if (rn.HasValue("tubeDepth")) tubeDepth = MSL.Modules.Number(rn.GetValue("tubeDepth"));
                coreSlot = -1; abradeSlot = -1;
                foreach (ConfigNode bn in rn.GetNodes("BIT"))
                {
                    Bit bt = new Bit { slot = int.Parse(bn.GetValue("slot"), CultureInfo.InvariantCulture), kind = bn.GetValue("kind") ?? "" };
                    bt.t = bn.HasValue("mesh") ? part.FindModelTransform(bn.GetValue("mesh")) : null;
                    if (bt.t != null) { bt.pos0 = bt.t.localPosition; bt.rot0 = bt.t.localRotation; }
                    bt.axis = bn.HasValue("axis") ? MSL.Modules.Vec(bn.GetValue("axis")).normalized : Vector3.forward;
                    if (bn.HasValue("tangs")) bt.tangs = MSL.Modules.Vec(bn.GetValue("tangs")).normalized;
                    if (bn.HasValue("length")) bt.length = MSL.Modules.Number(bn.GetValue("length"));
                    bits.Add(bt);
                    if (bt.kind == "corer" && (coreSlot < 0 || bt.slot == slotLower)) coreSlot = bt.slot;
                    if (bt.kind == "abrader" && abradeSlot < 0) abradeSlot = bt.slot;
                }
                if (coreSlot < 0) coreSlot = slotLower;
                if (abradeSlot < 0) abradeSlot = coreSlot;
            }
            if (HighLogic.LoadedSceneIsEditor) bcDoors = false;
            PoseDoors(bcDoors ? DoorsEnd : 0f);
            if (bcSlot != "core" && bcSlot != "abrade" && bcSlot != "manual") bcSlot = "tube";
            if (rotor != null)
            {
                rotorAngle = Wrap(rotorAngle); rotorWant = rotorAngle; PoseRotor();
                bcSlot = NameFor(rotorAngle);
                if (HighLogic.LoadedSceneIsEditor) bitOut = -1;
            }
            rotorTo = bcSlot;
            ready = true;
            UpdateUI();
        }
        void Missing(string name) { bcInfo = KSP.Localization.Localizer.Format("#MSL_Perseverance_UI_missing_transform_1", name); }

        [KSPEvent(guiActive = true, guiActiveEditor = true, guiName = "#MSL_Perseverance_UI_Deploy_BC_doors", groupName = "bc", groupDisplayName = "#MSL_Perseverance_UI_SHA_bc", groupStartCollapsed = false)]
        public void ReleaseDoors()
        {
            if (!ready) return;
            if (HighLogic.LoadedSceneIsEditor) { preview = !preview; doorT = preview ? 0f : -1f; if (!preview) PoseDoors(0f); UpdateUI(); return; }
            if (!DeployDoors()) ScreenMessages.PostScreenMessage(MSL.Localization.Text.Get("#MSL_Perseverance_UI_bc_doors_arm_not_home"), 4f);
        }
        // The lower door swings into the ACA bay: released only while the SHA (when the rover has one) is parked at home.
        public bool DeployDoors()
        {
            if (!ready || doors.Count == 0 || bcDoors) return ready;
            ModuleSampleHandling sha = Sha;
            if (sha != null && !sha.Parked) return false;
            bcDoors = true; doorT = 0f;
            if (HighLogic.LoadedSceneIsFlight) ScreenMessages.PostScreenMessage(MSL.Localization.Text.Get("#MSL_Perseverance_UI_bc_doors_deployed"), 4f);
            UpdateUI();
            return true;
        }
        public bool TurnCarousel(string slot)
        {
            if (!ready || doors.Count == 0) return true;
            ModuleSampleHandling sha = Sha;
            if (!bcDoors || doorT >= 0f || sha != null && sha.Sequencing || docked) return false;
            if (slot == "tube" && bitOut == coreSlot) return false;
            if (rotorT >= 0f) return rotorTo == slot;
            if (slot != bcSlot) { rotorTo = slot; rotorT = 0f; if (rotor != null) rotorWant = AngleFor(slot); UpdateUI(); }
            return true;
        }
        public void Dock(bool on) { docked = on; dockWant = on ? dockTurn : 0f; UpdateUI(); }
        // in flight the launch doors must be released first (as TurnCarousel); the editor turns it freely for a preview.
        // docked is not saved on purpose: only a running arm op docks, and every op's end (EndArmOpExtra) undocks
        bool CanTurnRotor { get { ModuleSampleHandling sha = Sha; return ready && rotor != null && (HighLogic.LoadedSceneIsEditor || DoorsOpen) && (sha == null || !sha.Busy) && rotorT < 0f && doorT < 0f && !docked && bitOut < 0; } }
        void TurnRotor(int dir)
        {
            if (!CanTurnRotor) return;
            rotorWant = Wrap(Mathf.Round(rotorAngle / rotorStep - dir) * rotorStep); rotorTo = NameFor(rotorWant); rotorT = 0f; UpdateUI();
        }
        [KSPEvent(guiActive = true, guiActiveEditor = true, guiName = "#MSL_Perseverance_UI_Rotor_next", groupName = "bc", groupDisplayName = "#MSL_Perseverance_UI_SHA_bc", groupStartCollapsed = false)]
        public void RotorNext() { TurnRotor(1); }
        [KSPEvent(guiActive = true, guiActiveEditor = true, guiName = "#MSL_Perseverance_UI_Rotor_prev", groupName = "bc", groupDisplayName = "#MSL_Perseverance_UI_SHA_bc", groupStartCollapsed = false)]
        public void RotorPrev() { TurnRotor(-1); }
        float DoorsEnd { get { float e = 0f; foreach (Door d in doors) e = Mathf.Max(e, d.start + d.time); return e + SETTLE; } }
        void PoseDoors(float t)
        {
            foreach (Door d in doors)
            {
                float x = (t - d.start) / d.time, a;
                if (x <= 0f) a = 0f;
                else if (x < 1f) a = x * x;
                else { float y = (x - 1f) * d.time; a = 1f - .035f * Mathf.Exp(-8f * y) * Mathf.Abs(Mathf.Sin(20f * y)); }
                d.t.localRotation = d.rot0 * Quaternion.AngleAxis(d.open * a, d.axis);
            }
        }
        void Animate(float dt)
        {
            if (doorT >= 0f) { doorT += dt; float end = DoorsEnd; PoseDoors(Mathf.Min(doorT, end)); if (doorT >= end) doorT = -1f; }
            if (rotorT >= 0f)
            {
                if (rotor != null)
                {
                    rotorAngle = Mathf.MoveTowardsAngle(rotorAngle, rotorWant, rotorRate * dt); PoseRotor();
                    if (Mathf.Abs(Mathf.DeltaAngle(rotorAngle, rotorWant)) < 1e-3f) { rotorAngle = rotorWant; PoseRotor(); rotorT = -1f; bcSlot = rotorTo; }
                }
                else if ((rotorT += dt) >= rotorTime) { rotorT = -1f; bcSlot = rotorTo; }
            }
            if (dock != null && dockCur != dockWant) { dockCur = Mathf.MoveTowards(dockCur, dockWant, 2f * dt); dock.localRotation = dockRot0 * Quaternion.AngleAxis(dockCur, dockAxis); }
        }

        // what the PAW shows was last built from (uiFlags -1: never): the event lookups and formatting run only on a change
        int uiFlags = -1, uiUpper;
        string uiSlot;
        void UpdateUI()
        {
            bool editor = HighLogic.LoadedSceneIsEditor, turning = rotorT >= 0f, turn = CanTurnRotor;
            string slot = turning ? rotorTo : bcSlot;
            int upper = slot == "manual" ? UpperSlot(turning ? rotorWant : rotorAngle) : 0;
            int flags = (editor ? 1 : 0) | (turn ? 2 : 0) | (bcDoors ? 4 : 0) | (preview ? 8 : 0) | (turning ? 16 : 0) | (docked ? 32 : 0);
            if (flags == uiFlags && upper == uiUpper && slot == uiSlot) return;
            uiFlags = flags; uiUpper = upper; uiSlot = slot;
            Events["RotorNext"].active = Events["RotorPrev"].active = turn;
            Events["ReleaseDoors"].active = doors.Count > 0 && (editor || !bcDoors);
            Events["ReleaseDoors"].guiName = MSL.Localization.Text.Get(editor && preview ? "#MSL_Perseverance_UI_Close_BC_doors" : "#MSL_Perseverance_UI_Deploy_BC_doors");
            Fields["bcInfo"].guiActive = doors.Count > 0 || rotor != null;
            bcInfo = !bcDoors ? MSL.Localization.Text.Get("#MSL_Perseverance_UI_bc_closed") : BcText(slot, turning ? rotorWant : rotorAngle);
            if (turning) bcInfo = string.Format(MSL.Localization.Text.Pattern("#MSL_Perseverance_UI_bc_turning"), bcInfo);
            if (docked) bcInfo = string.Format(MSL.Localization.Text.Pattern("#MSL_Perseverance_UI_bc_docked"), bcInfo);
        }

        public void Update()
        {
            if (!ready || HighLogic.LoadedSceneIsFlight && vessel != null && vessel.packed) return;
            Animate(Time.deltaTime);
            UpdateUI();
        }
    }
}
