// Closed aeroshell payload shielding through the stock cargo-bay contract, recomputed on load/unpack and attachment
// changes; the payload is exposed as soon as either shell separates. While closed, every payload mesh leaves the
// re-entry FX layer, so no payload flame shows through the closed shell.
using System.Collections.Generic;
using UnityEngine;

namespace MSLAeroshell
{
    public class ModuleMSLAeroshellShield : PartModule, IAirstreamShield
    {
        [KSPField] public string heatShieldNode = "top";
        [KSPField] public string payloadNode = "payload";
        [KSPField] public float maxPayloadRadius = 2.1f;
        [KSPField] public float minPayloadY = -1.33f;
        [KSPField] public float maxPayloadY = 0.55f;
        [KSPField] public float sealRadius = 2.2248f;   // backshell OML at the seal, y = 0 in this part's frame
        // Shell layers under the TPS: moved to a layer the flight camera draws and the FX cameras do not, or the stock FX
        // draws a second, brighter flame cone inside the outer one.
        [KSPField] public string noFlameMeshes = "HS_Struct_Sandwich,HS_Inner_ThermalBlanket,HS_MEDLI_Harness,HS_Frame_ShoulderCloseoutRing,HS_Interface_SeparationRing,BS_Struct_Sandwich,BS_BIP_Plate_Al,BS_Interface_SeparationRing,BS_TPS_SLA561V,BS_BIP_TPS_AcusilII,BS_PCC_BaseFastenerPorts,BS_PCC_Closeout_Covers,BS_PCC_TLGA_Fasteners,BS_PCC_Lid_TPS_AcusilII,BS_PCC_Lid_InnerFacesheet,BS_PCC_Lid_Fasteners,BS_Mortar_Canister,BS_Mortar_Breech,BS_Mortar_Initiators";
        // Child parts searched for noFlameMeshes too (PCC lid and mortar), and the entry balance masses while the flame
        // proxy stands in for the shell.
        [KSPField] public string noFlameChildParts = "MSL.AS.Parachute,MSL.EBMD";
        // Payload meshes on noFlameLayer and the layer each came from. Firefly builds envelopes from every renderer except
        // layer 1 and is asked to rebuild after a layer change.
        readonly Dictionary<MeshRenderer, int> payloadLayer = new Dictionary<MeshRenderer, int>();
        bool fireflyDirty;
        float nextFirefly;
        [KSPField] public int noFlameLayer = 1;
        Light glow;
        Camera velCam, fxDepthCam;
        float nextLayerCheck;
        // Flame proxy: while the heat shield is on, every shell mesh goes to noFlameLayer and one smooth body of revolution
        // (proxyTriangles) stands in for the closed shell on the FX layer, drawn only by the stock FX cameras. Firefly uses
        // a transform named "atmofx_envelope" as the part's only envelope, hence the name. Removed with the heat shield.
        // proxyProfile: closed OML as y,r pairs in seal radii, backshell frame (y = 0 at the seal, nose toward +y).
        [KSPField] public bool flameProxy = true;
        [KSPField] public int proxyTriangles = 10000;
        [KSPField] public int proxySegments = 96;
        [KSPField] public string proxyProfile = "0.4088,0.0000;0.4079,0.0294;0.4054,0.0587;0.4011,0.0878;0.3952,0.1166;0.3875,0.1450;0.3783,0.1729;0.0850,0.9784;0.0807,0.9860;0.0754,0.9929;0.0690,0.9989;0.0618,1.0038;0.0539,1.0076;0.0455,1.0101;0.0369,1.0112;0.0281,1.0110;0.0195,1.0095;0.0113,1.0066;0.0036,1.0025;-0.4067,0.6935;-0.6155,0.3457;-0.6497,0.2863;-0.8596,0.1717;-0.8596,0.0000";
        // Proxy scale-up about its middle, so it lies just outside the faceted real skin (0 gives patchy flames).
        [KSPField] public float proxyInflate = 0.02f;
        // The proxy ends at this y (seal radii, backshell frame) and is open behind it; the real backshell still occludes.
        // -1 or less: the whole closed shell.
        [KSPField] public float proxyAftY = -0.2f;
        // proxyAftY when Firefly is installed (Firefly draws the aft band as a flaming ring on the backshell).
        [KSPField] public float proxyAftYFirefly = 0f;
        static bool FireflyInstalled() { return MSL.Modules.Loaded("Firefly"); }
        // Pockets of the balance masses are left out of the proxy (within proxyPocketRadius of nodes named proxyPocketNodes).
        [KSPField] public string proxyPocketNodes = "ebmd";
        [KSPField] public float proxyPocketRadius = 0.035f;
        GameObject proxy;
        MeshRenderer proxyRenderer;
        Camera fxCam;
        readonly List<GameObject> proxyMoved = new List<GameObject>();
        [KSPField(guiName = "#MSL_Aeroshell_UI_Payload_protection", groupName = "mslEDL", groupDisplayName = "#MSL_Aeroshell_UI_grp_EDL")]
        public string status = MSL.Localization.Text.Get("#MSL_Aeroshell_UI_open");

        readonly HashSet<Part> protectedParts = new HashSet<Part>();
        readonly HashSet<Part> wanted = new HashSet<Part>();
        readonly HashSet<Part> visited = new HashSet<Part>();
        readonly Stack<Part> todo = new Stack<Part>();
        // Hotspot 6: the protected-membership walk only changes when the vessel topology changes
        // (attachment, decoupling, off-rails), which the events below already report; the
        // per-physics-tick Refresh is therefore gated behind this flag instead of recomputing
        // the branch walk and its HashSet operations every frame.
        bool refreshDirty = true;
        // Hotspot 7: name lists split once from the config strings (they were re-split every 2 s
        // before) and one reusable renderer buffer for the subtree scans that used to allocate an
        // array per call.
        List<string> noFlameNames, childPartNames, pocketPrefixes;
        readonly List<MeshRenderer> layerScan = new List<MeshRenderer>();

        void EnsureNameLists()
        {
            if (noFlameNames != null) return;
            noFlameNames = SplitList(noFlameMeshes);
            childPartNames = SplitList(noFlameChildParts);
            pocketPrefixes = SplitList(proxyPocketNodes);
        }

        static List<string> SplitList(string s)
        {
            var r = new List<string>();
            if (!string.IsNullOrEmpty(s))
                foreach (string x in s.Split(',')) r.Add(x);
            return r;
        }

        public bool ClosedAndLocked()
        {
            if (part == null || vessel == null) return false;
            AttachNode cap = part.FindAttachNode(heatShieldNode);
            AttachNode payload = part.FindAttachNode(payloadNode);
            Part hs = cap != null ? cap.attachedPart : null;
            return hs != null && hs.vessel == vessel && hs.partInfo != null &&
                hs.partInfo.name == "MSL.HeatShield" && payload != null &&
                payload.attachedPart != null && payload.attachedPart.vessel == vessel;
        }

        public Vessel GetVessel() { return vessel; }
        public Part GetPart() { return part; }

        public override void OnStart(StartState state)
        {
            base.OnStart(state);
            EnsureNameLists();
            if (!HighLogic.LoadedSceneIsFlight) return;
            GameEvents.onVesselWasModified.Add(OnModified);
            GameEvents.onVesselGoOffRails.Add(OnModified);
            // Hotspot 6: a part dying anywhere (heat shield or payload decoupling) can open the
            // shell or shrink the protected set, so the next tick re-walks the branch.
            GameEvents.onPartDie.Add(OnAnyPartDie);
            Refresh();
            refreshDirty = false;
        }

        void OnModified(Vessel v) { if (v == vessel) { Refresh(); refreshDirty = false; nextLayerCheck = 0f; } }

        // not named OnPartDie: KSP sends the part a message of that name without the argument
        void OnAnyPartDie(Part p) { refreshDirty = true; }

        void FixedUpdate()
        {
            if (!HighLogic.LoadedSceneIsFlight) return;
            if (refreshDirty) { Refresh(); refreshDirty = false; }
            NoFlameLayers();
            if (fireflyDirty && Time.unscaledTime >= nextFirefly) FireflyRebuild();
        }

        // Every 2 s (the game puts part models back on layer 0 in places): inner shell layers off the FX layer.
        void NoFlameLayers()
        {
            if (noFlameMeshes.Length == 0) return;
            // the stock upstream-occlusion camera and the FX depth camera see layer 0 only: meshes moved off the
            // FX layer must still shadow what is downstream and hide the flames behind them
            int bit = 1 << noFlameLayer;
            if (velCam != null && (velCam.cullingMask & bit) == 0) velCam.cullingMask |= bit;
            if (fxDepthCam != null && (fxDepthCam.cullingMask & bit) == 0) fxDepthCam.cullingMask |= bit;
            if (Time.unscaledTime < nextLayerCheck) return;
            if (velCam == null) { GameObject g = GameObject.Find("velocity camera"); if (g != null) velCam = g.GetComponent<Camera>(); }
            if (fxDepthCam == null) { GameObject g = GameObject.Find("FXDepthCamera"); if (g != null) fxDepthCam = g.GetComponent<Camera>(); }
            nextLayerCheck = Time.unscaledTime + 2f;
            PayloadNoFlame();
            EnsureNameLists();
            List<string> names = noFlameNames;
            // the re-entry glow light reaches layer 0 only: let it light the meshes moved off the FX layer
            if (glow == null) { GameObject g = GameObject.Find("reentryGlowLight"); if (g != null) glow = g.GetComponent<Light>(); }
            if (glow != null) glow.cullingMask |= 1 << noFlameLayer;
            AttachNode cap = part.FindAttachNode(heatShieldNode);
            Part hs = cap != null ? cap.attachedPart : null;
            List<string> childParts = childPartNames;
            bool closed = flameProxy && hs != null && hs.vessel == vessel && hs.partInfo != null && hs.partInfo.name == "MSL.HeatShield";
            if (!closed) DropProxy(names);
            else
            {
                if (proxy == null) BuildProxy();
                // a jettisoned part (balance mass) flames on its own again
                for (int i = proxyMoved.Count - 1; i >= 0; i--)
                {
                    GameObject g = proxyMoved[i];
                    Part owner = g != null ? g.GetComponentInParent<Part>() : null;
                    if (g != null && owner != null && owner.vessel == vessel) continue;
                    if (g != null && g.layer == noFlameLayer && !names.Contains(g.name)) g.layer = 0;
                    proxyMoved.RemoveAt(i);
                }
                if (fxCam == null && FXCamera.Instance != null) fxCam = FXCamera.Instance.GetComponent<Camera>();
            }
            for (int k = -2; k < part.children.Count; k++)
            {
                Part p = k == -2 ? part : k == -1 ? hs : part.children[k];
                if (p == null || (k == -1 && (p.partInfo == null || p.partInfo.name != "MSL.HeatShield"))) continue;
                if (k >= 0 && (p.partInfo == null || !childParts.Contains(p.partInfo.name))) continue;
                // with the proxy, which flames for the whole shell, every mesh of these parts leaves the FX layer
                // hotspot 7: the subtree scan fills the reusable buffer
                layerScan.Clear();
                p.transform.GetComponentsInChildren(true, layerScan);
                for (int j = 0; j < layerScan.Count; j++)
                {
                    MeshRenderer mr = layerScan[j];
                    if (mr.gameObject.layer == 0 && (proxy != null ? mr != proxyRenderer : names.Contains(mr.name)) &&
                        mr.GetComponent<Collider>() == null && mr.GetComponentInParent<Part>() == p)
                    { mr.gameObject.layer = noFlameLayer; if (proxy != null) proxyMoved.Add(mr.gameObject); fireflyDirty = true; }
                }
            }
        }

        void BuildProxy()
        {
            Mesh mesh = ProxyMesh();
            if (mesh == null) { flameProxy = false; return; }
            Material mat = null;
            layerScan.Clear();
            part.transform.GetComponentsInChildren(true, layerScan);
            for (int j = 0; j < layerScan.Count && mat == null; j++)
                if (layerScan[j].sharedMaterial != null && layerScan[j].GetComponentInParent<Part>() == part)
                    mat = layerScan[j].sharedMaterial;
            if (mat == null) { flameProxy = false; return; }
            Transform model = part.transform.Find("model");
            if (model == null) model = part.transform;
            proxy = new GameObject("atmofx_envelope");
            proxy.layer = 0;
            proxy.transform.SetParent(model, false);
            proxy.transform.position = part.transform.position;
            proxy.transform.rotation = part.transform.rotation;
            Vector3 s = model.lossyScale;
            proxy.transform.localScale = new Vector3(1f / s.x, 1f / s.y, 1f / s.z);
            proxy.AddComponent<MeshFilter>().sharedMesh = mesh;
            proxyRenderer = proxy.AddComponent<MeshRenderer>();
            // a shell material: the stock FX cameras draw by replacement shader and need its RenderType tag
            proxyRenderer.sharedMaterial = mat;
            proxyRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            proxyRenderer.receiveShadows = false;
            proxyRenderer.enabled = false;
            Camera.onPreCull += ProxyPreCull;
            Camera.onPostRender += ProxyPostRender;
            fireflyDirty = true;
            Debug.Log("[MSLAeroshell] flame proxy: " + mesh.triangles.Length / 3 + " triangles stand in for the closed shell on the re-entry FX layer, cut at y " + (FireflyInstalled() ? proxyAftYFirefly : proxyAftY) + (FireflyInstalled() ? " (Firefly)" : " (stock FX)"));
        }

        void ProxyPreCull(Camera c)
        {
            if (proxyRenderer == null) return;
            proxyRenderer.enabled = c != null && ((object)c == (object)fxCam || (object)c == (object)velCam || (object)c == (object)fxDepthCam);
        }

        void ProxyPostRender(Camera c) { if (proxyRenderer != null) proxyRenderer.enabled = false; }

        // Heat shield gone (or proxy switched off): shell meshes return to the FX layer, except the ones the
        // name lists keep off it.
        void DropProxy(List<string> keep)
        {
            if (proxy == null && proxyMoved.Count == 0) return;
            Camera.onPreCull -= ProxyPreCull;
            Camera.onPostRender -= ProxyPostRender;
            if (proxy != null)
            {
                MeshFilter f = proxy.GetComponent<MeshFilter>();
                if (f != null && f.sharedMesh != null) Destroy(f.sharedMesh);
                // Firefly looks the envelope up by name on its next rebuild, before Destroy has taken effect
                proxy.name = "flame_proxy_removed";
                proxy.transform.SetParent(null, false);
                Destroy(proxy);
            }
            proxy = null;
            proxyRenderer = null;
            foreach (GameObject g in proxyMoved)
                if (g != null && g.layer == noFlameLayer && (keep == null || !keep.Contains(g.name))) g.layer = 0;
            proxyMoved.Clear();
            fireflyDirty = true;
        }

        // Closed body of revolution through proxyProfile. Profile corners are kept; the remaining rings go to the
        // longest spans, so the triangles are close to uniform along the outline.
        Mesh ProxyMesh()
        {
            var prof = new List<Vector2>();
            foreach (string pair in proxyProfile.Split(';'))
            {
                string[] yr = pair.Split(',');
                float y, r;
                if (yr.Length != 2 || !float.TryParse(yr[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out y) ||
                    !float.TryParse(yr[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out r)) continue;
                Vector2 pt = new Vector2(y * sealRadius, Mathf.Max(0f, r) * sealRadius);
                float cut = (FireflyInstalled() ? proxyAftYFirefly : proxyAftY) * sealRadius;
                if (pt.x < cut && prof.Count > 0)
                {
                    // the profile runs nose to lid (y falling): end it on the cut plane
                    Vector2 last = prof[prof.Count - 1];
                    if (last.x > cut + 1e-5f) prof.Add(Vector2.Lerp(last, pt, (last.x - cut) / (last.x - pt.x)));
                    break;
                }
                prof.Add(pt);
            }
            int seg = Mathf.Clamp(proxySegments, 8, 256);
            if (prof.Count < 3) return null;
            // triangles = 2 * seg * (stations - 2) with a pole at each end
            int stations = Mathf.Max(prof.Count, proxyTriangles / (2 * seg) + 2);
            var cuts = new int[prof.Count - 1];
            for (int extra = stations - prof.Count; extra > 0; extra--)
            {
                int best = 0; float bestLen = -1f;
                for (int i = 0; i < cuts.Length; i++)
                {
                    float len = (prof[i + 1] - prof[i]).magnitude / (cuts[i] + 1);
                    if (len > bestLen) { bestLen = len; best = i; }
                }
                cuts[best]++;
            }
            var line = new List<Vector2>();
            for (int i = 0; i < cuts.Length; i++)
                for (int k = 0; k <= cuts[i]; k++) line.Add(Vector2.Lerp(prof[i], prof[i + 1], k / (float)(cuts[i] + 1)));
            line.Add(prof[prof.Count - 1]);
            float eps = 1e-4f * sealRadius;
            var verts = new List<Vector3>();
            var first = new int[line.Count];
            for (int i = 0; i < line.Count; i++)
            {
                first[i] = verts.Count;
                if (line[i].y <= eps) { verts.Add(new Vector3(0f, line[i].x, 0f)); continue; }
                for (int k = 0; k < seg; k++)
                {
                    float a = 2f * Mathf.PI * k / seg;
                    verts.Add(new Vector3(line[i].y * Mathf.Cos(a), line[i].x, line[i].y * Mathf.Sin(a)));
                }
            }
            var tris = new List<int>();
            for (int i = 0; i + 1 < line.Count; i++)
            {
                bool poleA = line[i].y <= eps, poleB = line[i + 1].y <= eps;
                if (poleA && poleB) continue;
                for (int k = 0; k < seg; k++)
                {
                    int k1 = (k + 1) % seg;
                    int a0 = first[i] + (poleA ? 0 : k), a1 = first[i] + (poleA ? 0 : k1);
                    int b0 = first[i + 1] + (poleB ? 0 : k), b1 = first[i + 1] + (poleB ? 0 : k1);
                    if (!poleB) { tris.Add(a0); tris.Add(b1); tris.Add(b0); }
                    if (!poleA) { tris.Add(a0); tris.Add(a1); tris.Add(b1); }
                }
            }
            CutPockets(verts, tris);
            if (proxyInflate != 0f)
            {
                Vector3 mid = new Vector3(0f, 0.5f * (prof[0].x + prof[prof.Count - 1].x), 0f);
                for (int i = 0; i < verts.Count; i++) verts[i] = mid + (verts[i] - mid) * (1f + proxyInflate);
            }
            var mesh = new Mesh();
            mesh.name = "MSL_FlameProxy";
            mesh.SetVertices(verts);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            // normals must face outward: flip the winding if they came out facing the axis
            Vector3[] n = mesh.normals;
            float outward = 0f;
            for (int i = 0; i < verts.Count; i++) outward += n[i].x * verts[i].x + n[i].z * verts[i].z;
            if (outward < 0f)
            {
                for (int i = 0; i < tris.Count; i += 3) { int t = tris[i]; tris[i] = tris[i + 1]; tris[i + 1] = t; }
                mesh.SetTriangles(tris, 0);
                mesh.RecalculateNormals();
            }
            mesh.RecalculateBounds();
            return mesh;
        }

        void CutPockets(List<Vector3> verts, List<int> tris)
        {
            if (proxyPocketNodes.Length == 0 || proxyPocketRadius <= 0f) return;
            EnsureNameLists();
            List<string> prefixes = pocketPrefixes;
            float rad = proxyPocketRadius * sealRadius;
            int cut = 0, pockets = 0;
            foreach (AttachNode node in part.attachNodes)
            {
                bool match = false;
                foreach (string pre in prefixes) if (pre.Length > 0 && node.id.StartsWith(pre)) match = true;
                if (!match) continue;
                pockets++;
                Vector3 axis = node.orientation.normalized;
                for (int i = tris.Count - 3; i >= 0; i -= 3)
                {
                    Vector3 a = verts[tris[i]], b = verts[tris[i + 1]], c = verts[tris[i + 2]];
                    bool hit = false;
                    // the node sits in the pocket, a little off the OML: points along its axis
                    for (int k = -2; k <= 2 && !hit; k++)
                    {
                        Vector3 q = node.position + axis * (k * 0.5f * rad);
                        hit = (ClosestOnTriangle(q, a, b, c) - q).sqrMagnitude < rad * rad;
                    }
                    if (hit) { tris.RemoveRange(i, 3); cut++; }
                }
            }
            if (pockets > 0) Debug.Log("[MSLAeroshell] flame proxy: " + cut + " triangles left out over " + pockets + " balance-mass pockets");
        }

        // Closest point of triangle abc to p (barycentric Voronoi regions).
        static Vector3 ClosestOnTriangle(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 ab = b - a, ac = c - a, ap = p - a;
            float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
            if (d1 <= 0f && d2 <= 0f) return a;
            Vector3 bp = p - b;
            float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
            if (d3 >= 0f && d4 <= d3) return b;
            float vc = d1 * d4 - d3 * d2;
            if (vc <= 0f && d1 >= 0f && d3 <= 0f) return a + ab * (d1 / (d1 - d3));
            Vector3 cp = p - c;
            float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
            if (d6 >= 0f && d5 <= d6) return c;
            float vb = d5 * d2 - d1 * d6;
            if (vb <= 0f && d2 >= 0f && d6 <= 0f) return a + ac * (d2 / (d2 - d6));
            float va = d3 * d6 - d5 * d4;
            if (va <= 0f && d4 - d3 >= 0f && d5 - d6 >= 0f) return b + (c - b) * ((d4 - d3) / ((d4 - d3) + (d5 - d6)));
            float den = 1f / (va + vb + vc);
            return a + ab * (vb * den) + ac * (vc * den);
        }

        // Also re-run every 2 s: the rover rig rebuilds component models after the shell closes, and the game puts part
        // models back on layer 0 in places.
        void PayloadNoFlame()
        {
            foreach (Part p in protectedParts)
            {
                if (p == null) continue;
                layerScan.Clear();
                p.transform.GetComponentsInChildren(true, layerScan);
                for (int j = 0; j < layerScan.Count; j++)
                {
                    MeshRenderer mr = layerScan[j];
                    int layer = mr.gameObject.layer;
                    // a collider on the same object would change its physics/raycast layer
                    if (layer == noFlameLayer || mr.GetComponent<Collider>() != null || mr.GetComponentInParent<Part>() != p) continue;
                    if (!payloadLayer.ContainsKey(mr)) payloadLayer[mr] = layer;
                    mr.gameObject.layer = noFlameLayer;
                    fireflyDirty = true;
                }
            }
        }

        void RestorePayload()
        {
            foreach (KeyValuePair<MeshRenderer, int> k in payloadLayer)
                if (k.Key != null && k.Key.gameObject.layer == noFlameLayer) k.Key.gameObject.layer = k.Value;
            if (payloadLayer.Count > 0) fireflyDirty = true;
            payloadLayer.Clear();
        }

        void Refresh()
        {
            wanted.Clear();
            visited.Clear();
            todo.Clear();
            if (ClosedAndLocked())
            {
                // Walk only the payload attachment branch. Never protect the
                // external cruise stage, heat shield or the backshell itself.
                visited.Add(part);
                todo.Push(part.FindAttachNode(payloadNode).attachedPart);
                while (todo.Count > 0)
                {
                    Part p = todo.Pop();
                    if (p == null || p.vessel != vessel || !visited.Add(p)) continue;
                    // A physicsless part goes with its parent: the rover's arm/mast components report a CoM 1 m
                    // ahead of the heat shield (model origin off the node), yet sit wholly inside the shell.
                    bool rides = p.physicalSignificance == Part.PhysicalSignificance.NONE && p.parent != null && wanted.Contains(p.parent);
                    Vector3 local = part.transform.InverseTransformPoint(p.transform.TransformPoint(p.CoMOffset));
                    if (!rides && (local.y < minPayloadY || local.y > maxPayloadY ||
                        local.x * local.x + local.z * local.z > maxPayloadRadius * maxPayloadRadius)) continue;
                    wanted.Add(p);
                    if (p.parent != null) todo.Push(p.parent);
                    foreach (Part child in p.children) todo.Push(child);
                }
            }
            bool changed = !protectedParts.SetEquals(wanted);
            foreach (Part p in protectedParts)
                if (p != null && !wanted.Contains(p)) p.RemoveShield(this);
            foreach (Part p in wanted)
                if (!protectedParts.Contains(p)) p.AddShield(this);
            // The PAW text only changes with membership count. Keep the
            // per-physics-tick geometry check without allocating new sets/text.
            if (protectedParts.Count != wanted.Count)
                status = wanted.Count > 0 ? KSP.Localization.Localizer.Format("#MSL_Aeroshell_UI_closed_1_payload_parts_shielded", wanted.Count.ToString()) : MSL.Localization.Text.Get("#MSL_Aeroshell_UI_open");
            protectedParts.Clear();
            protectedParts.UnionWith(wanted);
            wanted.Clear();
            visited.Clear();
            if (!changed) return;
            RestorePayload();
            PayloadNoFlame();
            Debug.Log("[MSLAeroshell] closed shell: " + payloadLayer.Count + " payload meshes of " + protectedParts.Count + " parts off the FX layer");
        }

        // Firefly is optional: found by name. Only a loaded effect is rebuilt; an unloaded one builds itself from the
        // current layers when the vessel enters the atmosphere.
        void FireflyRebuild()
        {
            nextFirefly = Time.unscaledTime + 1f;
            fireflyDirty = false;
            if (vessel == null || vessel.vesselModules == null) return;
            foreach (VesselModule vm in vessel.vesselModules)
            {
                if (vm == null || vm.GetType().Name != "AtmoFxModule") continue;
                try
                {
                    System.Type t = vm.GetType();
                    const System.Reflection.BindingFlags all = System.Reflection.BindingFlags.Instance |
                        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
                    object loaded = null;
                    var f = t.GetField("isLoaded", all);
                    if (f != null) loaded = f.GetValue(vm);
                    else { var pr = t.GetProperty("isLoaded", all); if (pr != null) loaded = pr.GetValue(vm, null); }
                    if (loaded is bool && !(bool)loaded) return;
                    // CreateVesselFx returns at once when the effect is already loaded; OnVesselPartCountChanged
                    // drops the envelopes and rebuilds them on the next frame
                    var m = t.GetMethod("OnVesselPartCountChanged", all, null, System.Type.EmptyTypes, null) ??
                        t.GetMethod("CreateVesselFx", all, null, System.Type.EmptyTypes, null);
                    if (m == null) return;
                    m.Invoke(vm, null);
                    Debug.Log("[MSLAeroshell] Firefly envelopes rebuilt (" + payloadLayer.Count + " payload meshes on layer " + noFlameLayer + ", skipped)");
                }
                catch (System.Exception e) { Debug.LogWarning("[MSLAeroshell] Firefly rebuild failed: " + e.Message); }
                return;
            }
        }

        void OnDestroy()
        {
            GameEvents.onVesselWasModified.Remove(OnModified);
            GameEvents.onVesselGoOffRails.Remove(OnModified);
            GameEvents.onPartDie.Remove(OnAnyPartDie);
            foreach (Part p in protectedParts) if (p != null) p.RemoveShield(this);
            protectedParts.Clear();
            EnsureNameLists();
            DropProxy(noFlameNames);
            RestorePayload();
            wanted.Clear();
            visited.Clear();
            todo.Clear();
        }
    }
}
