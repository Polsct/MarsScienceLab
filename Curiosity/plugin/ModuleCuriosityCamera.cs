// Camera window of the rover: a live picture from a point on the rover (VIEW nodes in the part config), opened from the
// arm's part menu. In automatic mode it shows the place where something is being done: the sampling bay while it works,
// the turret imager while it faces the ground, else the mast camera, which follows the turret.
//   VIEW  name     bay / turret / mast (the automatic choice goes by these)
//         title    button text
//         frame    model transform the camera sits on; without it (part not mounted) the view is not offered
//         pos, look, up   in that frame, model metres
//         fov, near       vertical field of view (deg), near clip (model m)
//         lamp            light beside the camera, only in this picture; 0 none
//         track           transform to look at while the arm works
using System.Collections.Generic;
using UnityEngine;

namespace MSLCuriosity
{
    public class ModuleCuriosityCamera : PartModule
    {
        class View { public string name, title, frame, track; public Vector3 pos, look, up; public float fov, near, lamp; public Transform t, target; }

        const int W = 512, H = 384;             // picture, px
        const float Shown = 400f, Period = .05f;   // picture width in the window (px before UI scale), s between pictures
        static Rect window = new Rect(60, 120, Shown + 20, 100);

        readonly List<View> views = new List<View>();
        ModuleCuriosityRig rig;
        Camera cam; Light lamp; RenderTexture picture;
        bool open, uiHidden;
        string locked = "";                     // view chosen by hand, "" automatic
        View shown;
        float next;

        public override void OnStart(StartState state)
        {
            Events["ToggleCamera"].guiActive = false;
            if (!HighLogic.LoadedSceneIsFlight || part.partInfo == null || part.partInfo.partConfig == null) return;
            rig = part.FindModuleImplementing<ModuleCuriosityRig>();
            foreach (ConfigNode m in part.partInfo.partConfig.GetNodes("MODULE"))
                if (m.GetValue("name") == moduleName) foreach (ConfigNode n in m.GetNodes("VIEW")) views.Add(Read(n));
            Events["ToggleCamera"].guiActive = rig != null && views.Count > 0;
            GameEvents.onHideUI.Add(HideUI);
            GameEvents.onShowUI.Add(ShowUI);
        }
        static View Read(ConfigNode n)
        {
            View v = new View { name = n.GetValue("name"), title = MSL.Localization.Text.Get(n.GetValue("title")), frame = n.GetValue("frame"), track = n.GetValue("track") };
            v.pos = MSL.Modules.Vec(n.GetValue("pos")); v.look = MSL.Modules.Vec(n.GetValue("look")); v.up = MSL.Modules.Vec(n.GetValue("up"));
            v.fov = MSL.Modules.Number(n.GetValue("fov")); v.near = MSL.Modules.Number(n.GetValue("near")); v.lamp = MSL.Modules.Number(n.GetValue("lamp"));
            return v;
        }
        public void OnDestroy()
        {
            GameEvents.onHideUI.Remove(HideUI);
            GameEvents.onShowUI.Remove(ShowUI);
            Close();
        }
        void HideUI() { uiHidden = true; }
        void ShowUI() { uiHidden = false; }

        [KSPEvent(guiActive = true, guiName = "#MSL_Curiosity_UI_Camera", groupName = "arm", groupDisplayName = "#MSL_Curiosity_UI_grp_Arm", groupStartCollapsed = true)]
        public void ToggleCamera() { if (open) Close(); else Open(); }

        void Open()
        {
            open = true;
            picture = new RenderTexture(W, H, 24);
            cam = new GameObject("MSL_RoverCamera").AddComponent<Camera>();
            cam.enabled = false;                // drawn by hand in LateUpdate
            lamp = new GameObject("Lamp").AddComponent<Light>();
            lamp.transform.SetParent(cam.transform, false);
            lamp.type = LightType.Point; lamp.renderMode = LightRenderMode.ForcePixel; lamp.shadows = LightShadows.None; lamp.enabled = false;
        }
        void Close()
        {
            open = false; shown = null;
            if (cam != null) Destroy(cam.gameObject);
            if (picture != null) { picture.Release(); Destroy(picture); }
            cam = null; lamp = null; picture = null;
        }

        // The view's transform, or null while its part is not on the rover.
        Transform Frame(View v)
        {
            if (v.t == null || !v.t.IsChildOf(part.transform)) v.t = MSL.Modules.Find(part.transform, v.frame);
            return v.t;
        }
        View Named(string name)
        {
            foreach (View v in views) if (v.name == name && Frame(v) != null) return v;
            return null;
        }
        View Choose()
        {
            View v = locked == "" ? null : Named(locked);
            if (v == null && rig.BayStation != null) v = Named("bay");
            if (v == null && rig.ArmBusy)
            {
                v = Named("turret");
                float gap = rig.TurretClearance();   // < 0: no ground below; swinging past high up does not count
                if (v != null && (gap < 0f || gap > .4f * Mathf.Abs(v.t.lossyScale.x) || Vector3.Angle(v.t.TransformDirection(v.look), vessel.mainBody.position - v.t.position) > 30f)) v = null;
            }
            if (v == null) v = Named("mast");
            for (int i = 0; v == null && i < views.Count; i++) v = Named(views[i].name);
            return v;
        }

        bool Drawn { get { return open && !uiHidden && vessel != null && vessel.isActiveVessel && !MapView.MapIsEnabled; } }

        public void LateUpdate()
        {
            if (!Drawn || Time.unscaledTime < next || FlightCamera.fetch == null) return;
            next = Time.unscaledTime + Period;
            shown = Choose();
            if (shown == null) return;
            Transform t = shown.t;
            Vector3 eye = t.TransformPoint(shown.pos), look = t.TransformDirection(shown.look), up = t.TransformDirection(shown.up);
            if (!string.IsNullOrEmpty(shown.track) && rig.ArmBusy)
            {
                if (shown.target == null) shown.target = MSL.Modules.Find(part.transform, shown.track);
                if (shown.target != null) { look = shown.target.position - eye; up = eye - (Vector3)vessel.mainBody.position; }
            }
            Quaternion rot = Quaternion.LookRotation(look, up);
            float scale = Mathf.Abs(t.lossyScale.x);
            // the sky, the planets, the scene: one picture out of the game's own three cameras
            if (ScaledCamera.Instance != null)
            {
                Draw(ScaledCamera.Instance.galaxyCamera, null, rot, 0f);
                Draw(ScaledCamera.Instance.cam, (Vector3)ScaledSpace.LocalToScaledSpace((Vector3d)eye), rot, 0f);
            }
            lamp.transform.localPosition = new Vector3(0f, .25f * scale, 0f);
            lamp.intensity = shown.lamp; lamp.range = 3f * scale; lamp.enabled = shown.lamp > 0f;
            try { Draw(FlightCamera.fetch.mainCamera, eye, rot, shown.near * scale); }
            finally { lamp.enabled = false; }
        }
        void Draw(Camera like, Vector3? eye, Quaternion rot, float near)
        {
            if (like == null) return;
            cam.CopyFrom(like);
            cam.enabled = false;
            cam.targetTexture = picture;
            cam.rect = new Rect(0, 0, 1, 1);
            cam.ResetProjectionMatrix(); cam.ResetWorldToCameraMatrix();
            cam.aspect = (float)W / H; cam.fieldOfView = shown.fov;
            if (near > 0f) cam.nearClipPlane = near;
            cam.transform.SetPositionAndRotation(eye ?? like.transform.position, rot);
            cam.Render();
        }

        void OnGUI()
        {
            if (!Drawn) return;
            float scale = GameSettings.UI_SCALE;
            Matrix4x4 old = GUI.matrix;
            GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1));
            GUI.skin = HighLogic.Skin;
            window = GUILayout.Window(GetInstanceID(), window, DrawWindow, MSL.Localization.Text.Get("#MSL_Curiosity_UI_Camera"));
            window.x = Mathf.Clamp(window.x, 0, Mathf.Max(0, Screen.width / scale - window.width));
            window.y = Mathf.Clamp(window.y, 0, Mathf.Max(0, Screen.height / scale - 40));
            GUI.matrix = old;
        }
        void DrawWindow(int id)
        {
            Rect r = GUILayoutUtility.GetRect(Shown, Shown * H / W);
            if (picture != null && shown != null) GUI.DrawTexture(r, picture, ScaleMode.StretchToFill, false);
            GUILayout.Label(rig.BayStation ?? rig.armTask);
            GUILayout.BeginHorizontal();
            if (GUILayout.Toggle(locked == "", MSL.Localization.Text.Get("#MSL_Curiosity_UI_Camera_auto"), HighLogic.Skin.button)) locked = "";
            foreach (View v in views)
                if (v.t != null || Frame(v) != null)
                    if (GUILayout.Toggle(locked == v.name, v.title, HighLogic.Skin.button)) locked = v.name;
            GUILayout.EndHorizontal();
            if (GUILayout.Button(MSL.Localization.Text.Get("#MSL_Curiosity_UI_Camera_close"))) { Close(); GUIUtility.ExitGUI(); }
            GUI.DragWindow();
        }
    }
}
