using System.Globalization;
using UnityEngine;
// Module lookup by name without KSP's "Cannot find module" log line (the status window scans every part).
namespace MSL
{
    internal static class Modules
    {
        // The part's module whose moduleName (the class name) is `name`, else the first one of a class derived from it
        // (ModuleCuriosityRig also finds MSLPerseverance.ModulePerseveranceRig), else null; never logs.
        internal static PartModule Named(Part part, string name)
        {
            if (part == null || string.IsNullOrEmpty(name)) return null;
            PartModuleList list = part.Modules;
            for (int i = 0; i < list.Count; i++)
                if (list[i] != null && list[i].moduleName == name) return list[i];
            for (int i = 0; i < list.Count; i++)
                if (list[i] != null && Derives(list[i].GetType(), name)) return list[i];
            return null;
        }

        // A MODULE name in a part config (moduleName) is the class `baseName` or a class derived from it.
        internal static bool IsA(string moduleName, string baseName)
        {
            if (string.IsNullOrEmpty(moduleName)) return false;
            if (moduleName == baseName) return true;
            System.Type t = AssemblyLoader.GetClassByName(typeof(PartModule), moduleName);
            return t != null && Derives(t, baseName);
        }

        static bool Derives(System.Type t, string baseName)
        {
            for (t = t == null ? null : t.BaseType; t != null && t != typeof(PartModule); t = t.BaseType)
                if (t.Name == baseName) return true;
            return false;
        }

        // The part that carries the parachute module (RealChute, or the plugin's own without it): `part` itself, or
        // the parachute part mounted on it (MSL_AS_Parachute on the backshell's mortar node).
        internal static Part ChutePart(Part part)
        {
            if (part == null) return null;
            if (HasChute(part)) return part;
            for (int i = 0; i < part.children.Count; i++)
                if (HasChute(part.children[i])) return part.children[i];
            return null;
        }

        static bool HasChute(Part p)
        {
            return p != null && (Named(p, "RealChuteModule") != null || Named(p, "ModuleMSLParachute") != null);
        }

        // First descendant (by exact name) under t, else null. One copy: was in CuriosityComponent and CuriosityRig.
        internal static Transform Find(Transform t, string name)
        {
            if (t == null) return null;
            if (t.name == name) return t;
            foreach (Transform c in t) { Transform f = Find(c, name); if (f != null) return f; }
            return null;
        }

        internal static float Number(string s) { return float.Parse(s, CultureInfo.InvariantCulture); }
        internal static Vector2 V2(string s) { string[] a = s.Split(','); return new Vector2(Number(a[0]), Number(a[1])); }

        // "x,y,z" -> Vector3 (zero if fewer than 3 values)
        internal static Vector3 Vec(string s)
        {
            string[] a = s.Split(',');
            return a.Length < 3 ? Vector3.zero : new Vector3(Number(a[0]), Number(a[1]), Number(a[2]));
        }

        // A plugin is loaded, by its KSP name (the KSPAssembly attribute's, when it has one) or its assembly name.
        internal static bool Loaded(string name)
        {
            foreach (AssemblyLoader.LoadedAssembly a in AssemblyLoader.loadedAssemblies)
                if (a.name == name || a.assembly != null && string.Equals(a.assembly.GetName().Name, name, System.StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        // The variant for a node in "node:variant,node:variant", or null.
        internal static string VariantFor(string pairs, string nodeId)
        {
            foreach (string pair in pairs.Split(','))
            {
                string[] kv = pair.Split(':');
                if (kv.Length == 2 && kv[0].Trim() == nodeId) return kv[1].Trim();
            }
            return null;
        }
    }
}
