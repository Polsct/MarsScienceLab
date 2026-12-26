// Ingenuity Mars Helicopter. On the rover it is a physicsless component (ModuleCuriosityComponent) lying on its side
// under the debris shield (its own part, MSL_Ingenuity_Shield: ModuleIngenuityShield), its battery topped up from the
// rover. Delivery follows the Mars Helicopter Delivery System
// (MHDS) sequence of sols 30-43, 2021 (NASA/JPL releases of 2020-06-23 and 2021-03-23, Spaceflight Now 2021-03-30),
// compressed in time:
//   1. Drop shield: the graphite composite debris shield falls off (its decoupler fires; from this menu or its own);
//      the rover then drives on to the airfield, and has to be off the shield before the next steps. With no shield on the rover the helicopter starts here.
//   2. Deploy. Sol 1: a bolt-breaking device frees the launch lock that held the helicopter to the belly.
//      Sol 2: a cable-cutting pyro lets the spring-loaded arm swing the helicopter partway out of horizontal; the two
//      legs on its upper side (rover right, Leg_3 and Leg_4) spring out (WATSON sol 37, PIA24442). Sol 3: a small
//      electric motor pulls the arm on until it latches, the helicopter vertical (PIA24443).
//      Sol 4: a second pyro frees the two legs of the lower side, Leg_1 and Leg_2: out any earlier, they would swing
//      through the ground (6 cm deep) and lift the rover. It now hangs about 13 cm above the ground on a single bolt
//      and a few electrical connectors, and the rover charges its six cells (sol 5).
//   The rover side of the MHDS (ModuleMHDS) moves with it: the launch lock arm swings clear at the lock release, the
//   rotation arm that holds the top of the mast turns with the helicopter about its hinge.
//   3. Drop: the last bolt is cut, the helicopter falls the 13 cm and is its own vessel. The rover drives about
//      5 m clear (on Mars within 25 hours, so the sun reaches the solar panel) before the first flight.
// It flies on two coaxial rotors: thrust 2 Ct rho A (Omega R)^2, so it needs an atmosphere and its rotor speed, and a flight controller does what Ingenuity's did on Mars. Throttle commands the
// climb rate (half throttle holds height), pitch / roll the horizontal speed, yaw the turn rate; with the sticks
// centred it holds its position.
using System;
using UnityEngine;
using MSLCuriosity;
using KSP.Localization;

namespace MSLPerseverance
{
    public class ModuleIngenuity : PartModule
    {
        // rotors (two, coaxial) and their power
        [KSPField] public float rotorRadius = 0.605f;
        [KSPField] public float rpmHover = 2537f;
        [KSPField] public float rpmMax = 2800f;
        [KSPField] public float ctMax = 0.012f;           // thrust coefficient per rotor at full collective
        [KSPField] public float powerHover = 0.36f;       // EC/s in hover (1 EC/s = 1 kW)
        [KSPField] public float spinUpTime = 12f;         // s, rest to hover speed
        // flight controller
        [KSPField] public float maxClimb = 3f;            // m/s
        [KSPField] public float maxSpeed = 5f;            // m/s, horizontal
        [KSPField] public float maxTilt = 15f;            // deg
        [KSPField] public float maxYawRate = 45f;         // deg/s
        // delivery
        [KSPField] public float deployTime = 10f;         // s, launch lock to the last two legs (on Mars sols 1-4)
        [KSPField] public float springFraction = 0.4f;    // share of the 90 deg swing done by the spring before the motor
                                                          // takes over (NASA: "tilted at an angle"; estimated, no figure)
        [KSPField] public float chargeRate = 0.03f;       // EC/s from the rover into the helicopter battery while attached
        [KSPField] public Quaternion stowRotation = Quaternion.identity;
        [KSPField] public Quaternion rotorTopStowed = Quaternion.identity;
        [KSPField] public Quaternion rotorBottomStowed = Quaternion.identity;
        [KSPField] public Quaternion leg1Stowed = Quaternion.identity;
        [KSPField] public Quaternion leg2Stowed = Quaternion.identity;
        [KSPField] public Quaternion leg3Stowed = Quaternion.identity;
        [KSPField] public Quaternion leg4Stowed = Quaternion.identity;

        // Hanging: vertical, all legs out, held by one bolt. (Before 2026-11-26 a released helicopter was saved as 3;
        // it is off the rover, so OnStart still makes it Released.)
        const int Stowed = 0, ShieldOff = 1, Deploying = 2, Hanging = 3, Released = 4;
        // Deploying, as shares of deployTime: lock release, cable cut + spring swing (then legs 3, 4), motor to the latch,
        // second pyro (legs 1, 2).
        const float ULock = 0.1f, USpring = 0.2f, ULatch = 0.75f, ULegs = 0.8f, ULegsOut = 0.85f;
        [KSPField(isPersistant = true)] public int stage = Stowed;
        [KSPField(isPersistant = true)] public float deployT = 0f;
        [KSPField(isPersistant = true)] public bool rotorsOn = false;
        [KSPField(isPersistant = true)] public float rpm = 0f;
        [KSPField(isPersistant = true)] public float rotorAngle = 0f;

        [KSPField(guiActive = true, guiActiveEditor = false, guiName = "#MSL_Perseverance_UI_Ingenuity_status", groupName = "ingenuity", groupDisplayName = "#MSL_Perseverance_UI_Ingenuity")]
        public string status = "";
        [KSPField(guiActive = true, guiActiveEditor = false, guiName = "#MSL_Perseverance_UI_Ingenuity_rotor", groupName = "ingenuity", groupDisplayName = "#MSL_Perseverance_UI_Ingenuity")]
        public string rotorInfo = "";

        Transform stow, rotorTop, rotorBottom;
        readonly Transform[] legs = new Transform[4];
        float thrust, lastPower;
        bool starved;

        public override void OnStart(StartState state)
        {
            base.OnStart(state);
            stow = part.FindModelTransform("Stow");
            rotorTop = part.FindModelTransform("Rotor_Top"); rotorBottom = part.FindModelTransform("Rotor_Bottom");
            for (int i = 0; i < 4; i++) legs[i] = part.FindModelTransform("Leg_" + (i + 1));
            // a helicopter loaded on its own (or one saved mid-swing) is out of the delivery system
            if (HighLogic.LoadedSceneIsFlight && stage < Released && part.parent == null) stage = Released;
            Isolate(HighLogic.LoadedSceneIsFlight && stage < Released);
            Solid(!HighLogic.LoadedSceneIsFlight || stage == Released);
            Pose();
            UpdateUI();
        }

        // ------------------------------------------------------------------ delivery
        bool OnRover { get { return part.parent != null && stage < Released; } }
        bool Still { get { return vessel != null && !vessel.packed && vessel.Landed && vessel.srfSpeed <= 0.05; } }
        // the debris shield part still on the rover (null: jettisoned, or never fitted in the editor)
        // Hotspot 12: the reference is cached - CheckShield runs every physics step for the whole
        // pre-deploy period and used to scan all rover children with FindModuleImplementing each
        // time. A cached shield is only re-checked for isDecoupled / still being a child of the
        // rover; a miss re-searches only while the stage still says Stowed (the first frame
        // without a shield moves the stage on to ShieldOff, so the scan runs at most once).
        ModuleIngenuityShield shieldCache;
        ModuleIngenuityShield Shield
        {
            get
            {
                if (shieldCache != null)
                {
                    Part p = shieldCache.part;
                    if (p != null && part.parent != null && p.parent == part.parent && !shieldCache.isDecoupled) return shieldCache;
                    shieldCache = null;   // jettisoned, or it left the rover
                }
                return shieldCache = RoverParts.Attached<ModuleIngenuityShield>(part.parent);
            }
        }
        // Stowed with no shield on the rover (jettisoned from its own menu, or left off): on to the next step.
        void CheckShield()
        {
            if (stage != Stowed || !OnRover || Shield != null) return;
            stage = ShieldOff;
            UpdateUI();
        }

        // Attached, the helicopter's battery is its own: the rover charges it but cannot draw on it.
        PartResource Battery { get { return part.Resources.Get("ElectricCharge"); } }
        void Isolate(bool on) { PartResource b = Battery; if (b != null) b.flowState = !on; }
        // On the rover its colliders are triggers: still there for the mouse, but no contact, so neither the ground nor
        // the falling debris shield can push the rover through it. (Physics.IgnoreCollision does not last: KSP's
        // CollisionManager sets every collider pair anew after a decouple.)
        void Solid(bool on) { foreach (Collider c in part.GetComponentsInChildren<Collider>(true)) c.isTrigger = !on; }
        // The jettisoned debris shield still lies under the helicopter: it would come down on it.
        bool OverShield
        {
            get
            {
                float near = ShieldClear * part.rescaleFactor;
                foreach (Vessel v in FlightGlobals.VesselsLoaded)
                    if (v != vessel && (v.transform.position - part.transform.position).sqrMagnitude < near * near
                        && v.rootPart != null && v.rootPart.FindModuleImplementing<ModuleIngenuityShield>() != null) return true;
                return false;
            }
        }
        const float ShieldClear = 1.3f;                   // m: half length of the shield (0.65) and reach of the legs (0.42), with margin
        // The rover stands still on the ground, clear of the shield; else says why not.
        bool Ready()
        {
            string why = !Still ? "#MSL_Perseverance_UI_Ingenuity_deploy_landed" : OverShield ? "#MSL_Perseverance_UI_Ingenuity_over_shield" : null;
            if (why != null) Message(why);
            return why == null;
        }
        void Charge(float dt)
        {
            PartResource b = Battery;
            if (b == null || vessel.packed) return;
            b.flowState = false;
            if (b.amount >= b.maxAmount) return;
            double got = part.RequestResource(b.info.id, Math.Min(chargeRate * dt, b.maxAmount - b.amount));
            if (got > 0) b.amount = Math.Min(b.maxAmount, b.amount + got);
        }

        [KSPEvent(guiActive = true, guiActiveUnfocused = true, unfocusedRange = 20, guiName = "#MSL_Perseverance_UI_Ingenuity_drop_shield", groupName = "ingenuity", groupDisplayName = "#MSL_Perseverance_UI_Ingenuity")]
        public void DropShield()
        {
            if (stage != Stowed || !OnRover) return;
            if (!Still) { Message("#MSL_Perseverance_UI_Ingenuity_deploy_landed"); return; }
            ModuleIngenuityShield sh = Shield;
            if (sh != null) sh.Jettison();
            stage = ShieldOff;
            UpdateUI();
        }

        [KSPEvent(guiActive = true, guiActiveUnfocused = true, unfocusedRange = 20, guiName = "#MSL_Perseverance_UI_Ingenuity_deploy", groupName = "ingenuity", groupDisplayName = "#MSL_Perseverance_UI_Ingenuity")]
        public void Deploy()
        {
            if (stage != ShieldOff || !OnRover || !Ready()) return;
            stage = Deploying; deployT = 0f;
            UpdateUI();
        }

        [KSPEvent(guiActive = true, guiActiveUnfocused = true, unfocusedRange = 20, guiName = "#MSL_Perseverance_UI_Ingenuity_drop", groupName = "ingenuity", groupDisplayName = "#MSL_Perseverance_UI_Ingenuity")]
        public void Drop()
        {
            if (stage != Hanging || !OnRover || !Ready()) return;
            Release();
        }

        static float Ramp(float u, float a, float b) { return Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(a, b, u)); }

        // Model pose for the delivery stage: after the lock release the spring swings the arm fast and partway, the
        // motor pulls it slowly on to the latch; the two upper legs spring out at the end of the spring swing, the two
        // lower ones at the second pyro, once it is vertical.
        // the delivery pose is only redone when its share u changes (NaN: never posed); the rotors every frame.
        // Every frame in the editor: ModuleCuriosityComponent.Rest puts the model back to its prefab pose on attach / detach
        float posedU = float.NaN;
        void Pose()
        {
            float u = stage >= Hanging ? 1f : stage == Deploying ? Mathf.Clamp01(deployT / Mathf.Max(deployTime, 0.1f)) : 0f;
            if (u != posedU || HighLogic.LoadedSceneIsEditor)
            {
                posedU = u;
                float f = Mathf.Clamp01(springFraction);
                float swing = u < USpring ? f * Ramp(u, ULock, USpring) : f + (1f - f) * Ramp(u, USpring, ULatch);
                if (stow != null) stow.localRotation = Quaternion.Slerp(stowRotation, Quaternion.identity, swing);
                float upper = Ramp(u, USpring, USpring + ULegsOut - ULegs), lower = Ramp(u, ULegs, ULegsOut);
                PoseLeg(0, leg1Stowed, lower); PoseLeg(1, leg2Stowed, lower); PoseLeg(2, leg3Stowed, upper); PoseLeg(3, leg4Stowed, upper);
                ModuleMHDS mhds = OnRover ? part.parent.FindModuleImplementing<ModuleMHDS>() : null;
                if (mhds != null) mhds.Set(Ramp(u, 0f, ULock), swing);
            }
            if (rotorTop != null) rotorTop.localRotation = rotorTopStowed * Quaternion.AngleAxis(rotorAngle, Vector3.up);
            if (rotorBottom != null) rotorBottom.localRotation = rotorBottomStowed * Quaternion.AngleAxis(-rotorAngle, Vector3.up);
        }
        void PoseLeg(int i, Quaternion stowed, float share) { if (legs[i] != null) legs[i].localRotation = Quaternion.Slerp(stowed, Quaternion.identity, share); }

        void Release()
        {
            stage = Released; deployT = deployTime;
            Isolate(false); Solid(true);
            ModuleCuriosityComponent c = part.FindModuleImplementing<ModuleCuriosityComponent>();
            if (c != null) c.Release();
            if (part.physicalSignificance == Part.PhysicalSignificance.NONE) part.PromoteToPhysicalPart();
            part.decouple(0f);
            if (vessel != null)
            {
                vessel.vesselName = Localizer.Format("#MSL_Perseverance_MSL_Ingenuity_title");   // partInfo.title may carry a prefix (RO: "non RO - ")
                vessel.vesselType = VesselType.Plane;
            }
            UpdateUI();
        }

        // ------------------------------------------------------------------ flight
        [KSPEvent(guiActive = true, guiActiveUnfocused = true, unfocusedRange = 20, guiName = "#MSL_Perseverance_UI_Ingenuity_rotors_on", groupName = "ingenuity", groupDisplayName = "#MSL_Perseverance_UI_Ingenuity")]
        public void RotorsOn() { if (stage == Released) { rotorsOn = true; starved = false; UpdateUI(); } }
        [KSPEvent(guiActive = true, guiActiveUnfocused = true, unfocusedRange = 20, guiName = "#MSL_Perseverance_UI_Ingenuity_rotors_off", groupName = "ingenuity", groupDisplayName = "#MSL_Perseverance_UI_Ingenuity")]
        public void RotorsOff() { rotorsOn = false; UpdateUI(); }
        [KSPAction(guiName = "#MSL_Perseverance_UI_Ingenuity_rotors_toggle")]
        public void ToggleRotors(KSPActionParam p) { if (rotorsOn) RotorsOff(); else RotorsOn(); }

        // Coaxial thrust available at this rotor speed and air density, kN.
        float ThrustCap(float atRpm, double rho)
        {
            return IngenuityAero.ThrustCap(atRpm, rho, rotorRadius, ctMax);
        }

        public void FixedUpdate()
        {
            if (!HighLogic.LoadedSceneIsFlight || vessel == null) return;
            float dt = TimeWarp.fixedDeltaTime;
            // the rover is gone before the drop: out of the delivery system, as in OnStart
            if (stage < Released && part.parent == null) { stage = Released; Isolate(false); Solid(true); UpdateUI(); }
            if (OnRover) { Charge(dt); CheckShield(); }
            if (stage == Deploying)
            {
                if (!vessel.packed)
                {
                    float T = Mathf.Max(deployTime, 0.1f);
                    deployT = Mathf.Min(deployT + dt, T);
                    if (deployT >= T) { stage = Hanging; UpdateUI(); }
                }
                return;
            }
            if (stage < Released) return;
            // a released helicopter loaded on its own is the root part: physical (its cfg makes it physicsless on the rover)
            if (stage == Released && part.parent == null && !vessel.packed && part.physicalSignificance == Part.PhysicalSignificance.NONE)
                part.PromoteToPhysicalPart();
            if (stage != Released || vessel.packed || part.Rigidbody == null) { thrust = 0f; return; }
            Fly(dt);
        }

        void Fly(float dt)
        {
            Rigidbody rb = part.Rigidbody;
            Vector3d com = vessel.CoM;
            Vector3 up = (com - vessel.mainBody.position).normalized;
            double rho = vessel.atmDensity;
            float g = (float)FlightGlobals.getGeeForceAtPosition(com).magnitude;
            float m = rb.mass;   // t: forces in kN. Not vessel.totalMass: KSP gives a part at least partRBMassMin (2 kg in the stock game), and gravity pulls on that
            FlightCtrlState c = vessel.ctrlState;
            Vector3 v = vessel.srf_velocity;
            float vz = Vector3.Dot(v, up);
            Vector3 vh = v - up * vz;
            // commands
            float x = (c.mainThrottle - 0.5f) * 2f, dead = 0.08f;
            float vzCmd = Mathf.Abs(x) < dead ? 0f : Mathf.Sign(x) * (Mathf.Abs(x) - dead) / (1f - dead) * maxClimb;
            Vector3 heliUp = part.transform.up;
            Vector3 fwd = Vector3.ProjectOnPlane(part.transform.right, up).normalized;          // helicopter +X
            Vector3 right = -Vector3.ProjectOnPlane(part.transform.forward, up).normalized;     // helicopter -Y
            Vector3 vhCmd = (fwd * -c.pitch + right * c.roll) * maxSpeed;
            float aMax = g * Mathf.Tan(maxTilt * Mathf.Deg2Rad);
            Vector3 aH = Vector3.ClampMagnitude((vhCmd - vh) * 0.8f, aMax);
            float aV = Mathf.Clamp((vzCmd - vz) * 1.5f, -0.5f * g, 0.5f * g);
            Vector3 need = up * (g + aV) + aH;                                   // wanted acceleration from thrust
            Vector3 dir = need.normalized;
            bool sitting = vessel.Landed && vzCmd <= 0f;
            float req = sitting ? 0f : m * need.magnitude / Mathf.Max(Vector3.Dot(heliUp, dir), 0.3f);
            // rotor speed: hover speed, more when the air is thin for the load (as Ingenuity did later in its mission)
            float target = rotorsOn && !starved ? (req > 0.9f * ThrustCap(rpmHover, rho) ? rpmMax : rpmHover) : 0f;
            rpm = Mathf.MoveTowards(rpm, target, rpmHover / Mathf.Max(spinUpTime, 0.1f) * dt);
            float cap = ThrustCap(rpm, rho);
            Vector3 alpha;
            bool applyTorque = IngenuityAero.ComputeControl(
                rpm, rpmHover, cap, req, m * g, rotorsOn && !starved, vessel.Landed,
                heliUp, dir, rb.angularVelocity, c.yaw * maxYawRate * Mathf.Deg2Rad,
                out thrust, out alpha);
            if (thrust > 0f) part.AddForce(heliUp * thrust);
            // attitude: thrust axis to the wanted direction, yaw rate from the stick (aerodynamic: none in vacuum)
            if (applyTorque) rb.AddTorque(alpha, ForceMode.Acceleration);
            // power: rotor drag at speed plus induced power with the load
            float w = m * g;
            float load = w > 0f ? thrust / w : 0f;
            float spin = rpmHover > 0f ? rpm / rpmHover : 0f;
            lastPower = rpm > 1f ? powerHover * (0.25f * spin * spin * spin + 0.75f * Mathf.Pow(load, 1.5f)) : 0f;
            if (rotorsOn && !starved && lastPower > 0f)
            {
                double want = lastPower * dt, got = part.RequestResource("ElectricCharge", want);
                if (got < want * 0.5) { starved = true; rotorsOn = false; Message("#MSL_Perseverance_UI_Ingenuity_no_power"); UpdateUI(); }
            }
            rotorAngle = Mathf.Repeat(rotorAngle + Mathf.Min(rpm, 780f) * 6f * dt, 360f);
        }

        // ------------------------------------------------------------------ display
        float uiTimer;
        public void Update()
        {
            if (HighLogic.LoadedSceneIsFlight && stage == Released && rpm > 1f && vessel != null && vessel.packed)
                rotorAngle = Mathf.Repeat(rotorAngle + Mathf.Min(rpm, 780f) * 6f * Time.deltaTime, 360f);
            Pose();
            if ((uiTimer -= Time.deltaTime) <= 0f) { uiTimer = 0.25f; UpdateUI(); }
        }

        void UpdateUI()
        {
            bool flight = HighLogic.LoadedSceneIsFlight;
            Events["DropShield"].guiActive = Events["DropShield"].guiActiveUnfocused = flight && stage == Stowed && Shield != null;
            Events["Deploy"].guiActive = Events["Deploy"].guiActiveUnfocused = flight && stage == ShieldOff && part.parent != null;
            Events["Drop"].guiActive = Events["Drop"].guiActiveUnfocused = flight && stage == Hanging && part.parent != null;
            Events["RotorsOn"].guiActive = Events["RotorsOn"].guiActiveUnfocused = flight && stage == Released && !rotorsOn;
            Events["RotorsOff"].guiActive = Events["RotorsOff"].guiActiveUnfocused = flight && stage == Released && rotorsOn;
            Fields["rotorInfo"].guiActive = flight && stage == Released;
            string key = stage == Stowed ? "#MSL_Perseverance_UI_Ingenuity_stowed"
                : stage == ShieldOff ? "#MSL_Perseverance_UI_Ingenuity_shield_off"
                : stage == Deploying ? "#MSL_Perseverance_UI_Ingenuity_deploying"
                : stage == Hanging ? "#MSL_Perseverance_UI_Ingenuity_hanging"
                : starved ? "#MSL_Perseverance_UI_Ingenuity_no_power"
                : !rotorsOn ? (rpm > 1f ? "#MSL_Perseverance_UI_Ingenuity_spinning_down" : "#MSL_Perseverance_UI_Ingenuity_landed")
                : rpm < rpmHover * 0.95f ? "#MSL_Perseverance_UI_Ingenuity_spinning_up"
                : vessel != null && vessel.Landed && thrust <= 0f ? "#MSL_Perseverance_UI_Ingenuity_ready" : "#MSL_Perseverance_UI_Ingenuity_flying";
            status = Localizer.Format(key);
            rotorInfo = string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:F0} rpm, {1:F1} N, {2:F0} W",
                rpm, thrust * 1000f, lastPower * 1000f);
        }

        void Message(string key) { ScreenMessages.PostScreenMessage(Localizer.Format(key), 4f, ScreenMessageStyle.UPPER_CENTER); }

        public override string GetInfo()
        {
            return Localizer.Format("#MSL_Perseverance_UI_Ingenuity_info", rotorRadius * 2f, rpmHover, powerHover * 1000f);
        }
    }

    // Rover side of the Mars Helicopter Delivery System: the rotation arm that holds Ingenuity by the top of its mast and
    // the launch lock arm, frames MHDS_Arm and MHDS_Lock of the rover body model (rest = after delivery, as the NASA
    // model shows them). ModuleIngenuity drives both through the deploy; the pose stays with the rover once the
    // helicopter has dropped.
    public class ModuleMHDS : PartModule
    {
        [KSPField] public string armFrame = "MHDS_Arm";
        [KSPField] public string lockFrame = "MHDS_Lock";
        [KSPField] public Vector3 armAxis = Vector3.right;
        [KSPField] public float armStowed = 90f;          // deg about armAxis from the rest (delivered) pose
        [KSPField] public Vector3 lockAxis = Vector3.right;
        [KSPField] public float lockStowed = 90f;
        [KSPField(isPersistant = true)] public float swing = 0f;     // 0 stowed (helicopter on its side) .. 1 vertical
        [KSPField(isPersistant = true)] public float lockOpen = 0f;  // 0 locked .. 1 clear

        Transform arm, lockArm;
        Quaternion armRest, lockRest;

        public override void OnStart(StartState state)
        {
            base.OnStart(state);
            arm = part.FindModelTransform(armFrame); lockArm = part.FindModelTransform(lockFrame);
            if (arm != null) armRest = arm.localRotation;
            if (lockArm != null) lockRest = lockArm.localRotation;
            Pose();
        }

        public void Set(float open, float s) { lockOpen = Mathf.Clamp01(open); swing = Mathf.Clamp01(s); Pose(); }

        void Pose()
        {
            if (arm != null) arm.localRotation = armRest * Quaternion.AngleAxis(armStowed * (1f - swing), armAxis);
            if (lockArm != null) lockArm.localRotation = lockRest * Quaternion.AngleAxis(lockStowed * (1f - lockOpen), lockAxis);
        }
    }
}
