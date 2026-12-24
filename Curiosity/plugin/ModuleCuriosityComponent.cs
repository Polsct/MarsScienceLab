// Rover component part: physicsless, attached to a rover node, its transform mounted inside the rover model under
// its rig frame, so ModuleCuriosityRig drives it and clicks still resolve to this part. Put back each frame, since
// KSP may move it (vessel load, pack/unpack, editor).
// A part with one MODEL per variant (the wheel: the geometry and its mirror image) shows the model of the selected
// ModulePartVariants variant; attaching it to a rover wheel node selects that node's variant.
// In the editor the part's link goes to its own rover node (OwnNode): it is mounted at its place whatever node it was
// dropped on, so a wrong node does not show, but it blocks the part that belongs there.
using System;
using System.Collections.Generic;
using UnityEngine;

[assembly: KSPAssembly("MSLCuriosity", 1, 1)]

namespace MSLCuriosity
{
    public class ModuleCuriosityComponent : PartModule
    {
        // Top rig link of the model ("Wheel" for the wheel models: renamed to the rover wheel node it is attached to);
        // empty for body-fixed geometry.
        [KSPField] public string link = "";
        // The rover part (part name) whose LINK table this component belongs to; empty = fits any rover. A rig mounts only
        // components that name its own part or none, and the surface pose comes from that rover's table.
        [KSPField] public string rover = "";
        // Body-fixed geometry: the part origin in the rover model frame (the model is shifted by it).
        [KSPField] public Vector3 mountPosition = Vector3.zero;
        // and its rotation in that frame
        [KSPField] public Quaternion mountRotation = Quaternion.identity;
        // "variant:model" pairs in MODEL order, and "node:variant" pairs: the variant a rover node takes on attach.
        [KSPField] public string variantModels = "";
        [KSPField] public string nodeVariants = "";
        string[] variantNames, variantStems;
        string activeVariant;
        Transform mount;
        Part seen;
        Transform[] owned;
        public bool IsWheel { get { return link == "Wheel"; } }
        // The rover link this part provides: the wheel link of the node it sits on (node WheelFL -> Wheel_FL; KSP node
        // ids cannot hold '_'), else the link itself.
        public string Instance
        {
            get
            {
                if (!IsWheel) return link;
                if (part.parent == null) return null;
                AttachNode n = part.parent.FindAttachNodeByPart(part);
                if (n != null && IsWheelNode(n.id)) return WheelLink(n.id);
                // not on a wheel node (surface attached in the VAB): the nearest wheel node
                float best = float.MaxValue; string id = null;
                Vector3 p = part.parent.transform.InverseTransformPoint(part.transform.position);
                foreach (AttachNode a in part.parent.attachNodes)
                    if (IsWheelNode(a.id) && (a.attachedPart == null || a.attachedPart == part) && (a.position - p).sqrMagnitude < best)
                    { best = (a.position - p).sqrMagnitude; id = a.id; }
                return id == null ? null : WheelLink(id);
            }
        }
        static bool IsWheelNode(string id) { return id.Length == 7 && id.StartsWith("Wheel"); }
        static string WheelLink(string id) { return "Wheel_" + id.Substring(5); }
        public Transform Top
        {
            get
            {
                if (link == "") return null;
                Transform root = ActiveModel();
                return root != null ? MSL.Modules.Find(root, IsWheel ? (Named ?? "Wheel") : link) : null;
            }
        }
        void ParseVariants()
        {
            if (variantNames != null || string.IsNullOrEmpty(variantModels)) return;
            List<string> names = new List<string>(), stems = new List<string>();
            foreach (string pair in variantModels.Split(','))
            {
                string[] kv = pair.Split(':');
                if (kv.Length == 2) { names.Add(kv[0].Trim()); stems.Add(kv[1].Trim()); }
            }
            if (names.Count > 1) { variantNames = names.ToArray(); variantStems = stems.ToArray(); }
        }
        // The instantiated MODEL of variant i: the child of "model" named after its model file, else by MODEL order.
        Transform VariantModel(Transform model, int i)
        {
            foreach (Transform c in model) if (c.name.IndexOf(variantStems[i], StringComparison.Ordinal) >= 0) return c;
            return model.childCount == variantNames.Length ? model.GetChild(i) : null;
        }
        // The model holding this part's rig links: the selected variant's MODEL, or the whole model.
        Transform ActiveModel()
        {
            Transform model = part.transform.Find("model");
            if (model == null || variantNames == null) return model;
            int i = Array.IndexOf(variantNames, activeVariant);
            Transform m = i >= 0 ? VariantModel(model, i) : null;
            return m ?? model;
        }
        // Show only the variant's MODEL. A wheel mounted on the rover hands its link name to the new model's "Wheel".
        void ApplyVariant(string v)
        {
            ParseVariants();
            if (variantNames == null || v == null) return;
            int idx = Array.IndexOf(variantNames, v);
            if (idx < 0) return;
            Transform model = part.transform.Find("model");
            if (model == null) return;
            bool changed = v != activeVariant;
            Transform oldTop = changed && IsWheel && Named != null ? Top : null;
            activeVariant = v;
            for (int i = 0; i < variantNames.Length; i++) { Transform m = VariantModel(model, i); if (m != null) m.gameObject.SetActive(i == idx); }
            if (!changed) return;
            if (oldTop != null) { oldTop.name = "Wheel"; Named = null; if (mount != null) Mount(mount); }
            Notify(part.parent);
        }
        void OnVariantApplied(Part p, PartVariant v) { if (p == part && v != null) ApplyVariant(v.Name); }
        // Editor: a wheel attached to a rover wheel node takes that node's variant (the player may switch it later).
        void MatchNode()
        {
            if (variantNames == null || part.parent == null) return;
            string inst = Instance;
            string want = inst != null ? MSL.Modules.VariantFor(nodeVariants, inst.Replace("_", "")) : null;
            if (want == null || want == activeVariant) return;
            ModulePartVariants mv = part.FindModuleImplementing<ModulePartVariants>();
            if (mv != null && (mv.SelectedVariant == null || mv.SelectedVariant.Name != want)) mv.SetVariant(want);
            ApplyVariant(want);
            if (EditorLogic.fetch != null && EditorLogic.fetch.ship != null) GameEvents.onEditorShipModified.Fire(EditorLogic.fetch.ship);
        }
        // Part prefab (loading): only the base variant's MODEL is shown, so the editor icon draws one wheel.
        public override void OnLoad(ConfigNode node)
        {
            base.OnLoad(node);
            if (HighLogic.LoadedScene != GameScenes.LOADING) return;
            ParseVariants();
            if (variantNames != null) { activeVariant = null; ApplyVariant(variantNames[0]); }
        }
        string Named;
        // The prefab's model transforms, in the same order as owned: the pose the part has when it is not on a rover.
        Transform[] rest;
        public override void OnStart(StartState state)
        {
            base.OnStart(state);
            ParseVariants();
            if (variantNames != null)
            {
                ModulePartVariants mv = part.FindModuleImplementing<ModulePartVariants>();
                activeVariant = null;
                ApplyVariant(mv != null && mv.SelectedVariant != null ? mv.SelectedVariant.Name : variantNames[0]);
                GameEvents.onVariantApplied.Add(OnVariantApplied);
            }
            Transform model = part.transform.Find("model");
            owned = model != null ? model.GetComponentsInChildren<Transform>(true) : new Transform[0];
            Transform pm = part.partInfo != null && part.partInfo.partPrefab != null ? part.partInfo.partPrefab.transform.Find("model") : null;
            Transform[] p = pm != null ? pm.GetComponentsInChildren<Transform>(true) : null;
            rest = p != null && p.Length == owned.Length ? p : null;
            if (mount == null) Rest();
            seen = part.parent; Notify(seen);
            checkNode = HighLogic.LoadedSceneIsEditor;
        }
        // Off the rover: the model goes back to its prefab pose and names (the rig moved and renamed links), and an arm or
        // mast stands at its own attach node in the surface pose, so the next attach node is not offset.
        void Rest()
        {
            mount = null; Named = null;
            if (!HighLogic.LoadedSceneIsEditor) return;
            if (rest != null)
                for (int i = 0; i < owned.Length; i++)
                {
                    Transform t = owned[i], r = rest[i]; if (t == null || r == null || !t.IsChildOf(part.transform)) continue;
                    t.name = r.name; t.localPosition = r.localPosition; t.localRotation = r.localRotation; t.localScale = r.localScale;
                }
            if (link != "" && !IsWheel)
            {
                Transform top = Top; Vector3 p; Quaternion q;
                if (top != null && SurfacePose(rover, link, out p, out q)) { top.localPosition = p; top.localRotation = q; }
            }
        }
        // The link's surface pose from the rover part's LINK table (rover body frame = this model's frame); with no rover
        // named, from the first rover part that has the link.
        static readonly Dictionary<string, KeyValuePair<Vector3, Quaternion>> poses = new Dictionary<string, KeyValuePair<Vector3, Quaternion>>();
        static bool SurfacePose(string roverName, string name, out Vector3 p, out Quaternion q)
        {
            KeyValuePair<Vector3, Quaternion> v;
            string key = roverName + "/" + name;
            if (!poses.TryGetValue(key, out v))
            {
                bool found = false;
                if (PartLoader.LoadedPartsList != null)
                    foreach (AvailablePart ap in PartLoader.LoadedPartsList)
                    {
                        if (found || ap == null || ap.partConfig == null || (roverName != "" && !SameName(ap.name, roverName))) continue;
                        foreach (ConfigNode m in ap.partConfig.GetNodes("MODULE"))
                        {
                            if (found || !MSL.Modules.IsA(m.GetValue("name"), "ModuleCuriosityRig")) continue;
                            foreach (ConfigNode l in m.GetNodes("LINK"))
                                if (l.GetValue("name") == name && l.HasValue("position") && l.HasValue("rotation"))
                                { v = new KeyValuePair<Vector3, Quaternion>(ConfigNode.ParseVector3(l.GetValue("position")), ConfigNode.ParseQuaternion(l.GetValue("rotation"))); found = true; break; }
                        }
                    }
                if (!found) { p = Vector3.zero; q = Quaternion.identity; return false; }
                poses[key] = v;
            }
            p = v.Key; q = v.Value; return true;
        }
        // True when this component fits the rover part of the given name.
        public bool FitsRover(string roverPart) { return rover == "" || SameName(rover, roverPart); }
        // Part names as written in a cfg or as loaded (KSP turns '_' into '.').
        static bool SameName(string a, string b) { return a.Replace('_', '.') == b.Replace('_', '.'); }
        // Where Place puts the part origin: mountPosition, or the rover's MOUNT position for this part (a rover that
        // carries another rover's component).
        Vector3 origin;
        // Called by the rover rig, never while it runs.
        public void Mount(Transform at) { Mount(at, mount != null ? origin : mountPosition); }
        public void Mount(Transform at, Vector3 position)
        {
            mount = at; origin = position;
            if (IsWheel)
            {
                Transform top = Top; string id = Instance;
                if (top != null && id != null) { top.name = id; Named = id; }
            }
            Place();
        }
        // Let go of the part before it leaves the rover in flight (a part that becomes physical and decouples): out of
        // the rover's model at unit scale, where it stands now. The rig mounts it again only while it is still a child.
        public void Release()
        {
            if (mount == null) return;
            mount = null; Named = null;
            part.transform.SetParent(null, true); part.transform.localScale = Vector3.one;
        }
        // Hotspot 10: the rover part of the mount used to be resolved with GetComponentInParent<Part>
        // every render frame per component (~16 components x hierarchy walk). It is cached per mount
        // transform and re-resolved only when the mount changes or the cached part went away.
        Part roverCached;
        Transform roverCachedFor;
        float roverInvScale = 1f;
        void Place()
        {
            if (mount == null) return;
            Transform t = part.transform;
            if (t.parent != mount) t.SetParent(mount, false);
            // every frame for every component: write only what differs (exact compare), so an unchanged pose does not mark the
            // component's transform hierarchy (and its renderers) changed
            if (!t.localPosition.Equals(origin)) t.localPosition = origin;
            if (!t.localRotation.Equals(mountRotation)) t.localRotation = mountRotation;
            // the mount sits in the rover's model, scaled by its rescaleFactor (stock scale without RSS); this part's own
            // model carries the same factor, so the part transform cancels the rover's (1 at 1:1)
            if (roverCachedFor != mount || roverCached == null)
            {
                roverCachedFor = mount;
                roverCached = mount.GetComponentInParent<Part>();
                roverInvScale = roverCached != null && roverCached != part ? 1f / Mathf.Max(roverCached.rescaleFactor, 1e-4f) : 1f;
            }
            Vector3 scale = Vector3.one * roverInvScale;
            if (!t.localScale.Equals(scale)) t.localScale = scale;
        }
        public void LateUpdate()
        {
            if (part.parent != seen)
            {
                // detached or moved in the VAB: both rovers find their links again
                Part old = seen; seen = part.parent;
                if (mount != null)
                {
                    // out of the old rover's model, at unit scale (Place set 1/rescaleFactor under it)
                    Transform keep = part.parent != null ? part.parent.transform : null;
                    if (part.transform.parent != keep && part.transform.IsChildOf(mount)) part.transform.SetParent(keep, true);
                    if (part.transform.IsChildOf(mount) == false) part.transform.localScale = Vector3.one;
                }
                Rest(); Left(old); Notify(seen);
                if (HighLogic.LoadedSceneIsEditor) { MatchNode(); checkNode = true; }
                return;
            }
            Place();
            // once the rig has mounted it (after an attach or a craft load)
            if (checkNode && mount != null) { checkNode = false; OwnNode(); }
        }
        // m at 1:1: how close this part's attach node, where it is mounted, must be to a rover node to be on it
        const float OwnNodeReach = 0.05f;
        bool checkNode;
        // Editor: on a rover stack node other than the one where its own attach node sits once mounted, the link moves to
        // that node if it is free (a belly pan dropped on Ingenuity's node left no node for the helicopter). Saved crafts
        // with the wrong link are put right when loaded.
        void OwnNode()
        {
            Part r = part.parent;
            if (r == null || EditorLogic.fetch == null) return;
            AttachNode on = r.FindAttachNodeByPart(part), mine = part.FindAttachNodeByPart(r);
            if (on == null || mine == null || on.nodeType != AttachNode.NodeType.Stack) return;
            Vector3 at = part.transform.TransformPoint(mine.position);
            Vector3 dir = part.transform.TransformDirection(mine.orientation).normalized;
            float reach = OwnNodeReach * Mathf.Max(r.rescaleFactor, 1e-4f);
            if ((r.transform.TransformPoint(on.position) - at).magnitude < reach) return;
            AttachNode best = null;
            foreach (AttachNode n in r.attachNodes)
            {
                if (n == on || n.nodeType != AttachNode.NodeType.Stack || n.attachedPart != null) continue;
                if (Vector3.Dot(r.transform.TransformDirection(n.orientation).normalized, dir) > -0.9f) continue;
                float d = (r.transform.TransformPoint(n.position) - at).magnitude;
                if (d < reach) { best = n; reach = d; }
            }
            if (best == null) return;
            Debug.Log("[MSL] " + part.partInfo.name + " moved from rover node " + on.id + " to its own node " + best.id);
            on.attachedPart = null; on.attachedPartId = 0;
            best.attachedPart = part; best.attachedPartId = part.flightID;
            if (EditorLogic.fetch.ship != null) GameEvents.onEditorShipModified.Fire(EditorLogic.fetch.ship);
        }
        static void Notify(Part p)
        {
            if (p == null) return;
            ModuleCuriosityRig rig = p.FindModuleImplementing<ModuleCuriosityRig>();
            if (rig != null) rig.MarkDirty();
        }
        // A body-fixed part gives the rig no links: when it leaves (the belly pan, Ingenuity) the rig runs on, since a
        // rebuild would cancel the arm job that dropped it.
        void Left(Part old) { if (link != "") Notify(old); }
        public void OnDestroy()
        {
            if (variantNames != null) GameEvents.onVariantApplied.Remove(OnVariantApplied);
            // The running rig takes the links out to the rover part transform; they go with this part.
            if (owned != null) foreach (Transform t in owned) if (t != null && !t.IsChildOf(part.transform)) Destroy(t.gameObject);
            Left(seen);
        }
    }
}
