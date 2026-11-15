using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using GLTFast;
using GLTFast.Export;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

/// <summary>
/// Procedurally builds a low-poly, multi-room modern office (18m x 14m, 3.2m ceiling) at the
/// origin and exports the OfficeInterior root as a binary glTF into the walkthrough web app.
///
/// Layout (top view, +X east, +Z north, entrance on the south wall):
///   Conference  X -9..-1, Z 0..7   | Cabin X -1..4.5, Z 0..7 | Pantry X 4.5..9, Z 0..7
///   Reception   X -9..-2, Z -7..0  | Workstation hub  X -2..9, Z -7..0
/// All doorways are 1.4m wide and 2.2m tall.
/// </summary>
public static class BuildOfficeInterior
{
    const string RootName = "OfficeInterior";
    const string ExportPath = @"C:\Projects\office-ar-walkthrough\public\office.glb";
    const string AssetDir = "Assets/OfficeInterior";
    const string ScenePath = AssetDir + "/OfficeInterior.unity";

    const float H = 3.2f;        // ceiling height
    const float DoorW = 1.4f;    // doorway width
    const float DoorH = 2.2f;    // doorway height
    const float EyeY = 1.65f;    // spawn waypoint height

    static Dictionary<string, Material> s_Mats;
    static Mesh s_Cube, s_Cyl, s_Ball;

    // ------------------------------------------------------------------ entry points

    [MenuItem("Tools/Build & Export Office Interior")]
    public static async void BuildAndExportMenu()
    {
        await BuildAndExport();
    }

    public static async Task<bool> BuildAndExport()
    {
        var root = Build();
        return await Export(root);
    }

    public static GameObject Build()
    {
        EnsureFolder(AssetDir);
        var scene = PrepareScene();
        foreach (var go in scene.GetRootGameObjects())
            if (go.name == RootName || go.name == "OfficeLighting") Object.DestroyImmediate(go);

        CreateMeshes();
        CreateMaterials();

        var root = new GameObject(RootName);
        SceneManager.MoveGameObjectToScene(root, scene);
        var t = root.transform;

        BuildArchitecture(Group(t, "Architecture"));
        BuildCeiling(Group(t, "Ceiling"));
        BuildReception(Group(t, "Zone_Reception"));
        BuildWorkstations(Group(t, "Zone_Workstations"));
        BuildConference(Group(t, "Zone_Conference"));
        BuildCabin(Group(t, "Zone_Cabin"));
        BuildPantry(Group(t, "Zone_Pantry"));
        BuildWaypoints(Group(t, "Waypoints"));

        BuildEditorLighting(scene);

        int tris = 0, renderers = 0;
        foreach (var mf in root.GetComponentsInChildren<MeshFilter>())
        {
            tris += (int)(mf.sharedMesh.GetIndexCount(0) / 3);
            renderers++;
        }
        Debug.Log($"[BuildOfficeInterior] Built {RootName}: {renderers} parts, {tris} triangles, {s_Mats.Count} materials.");
        if (tris > 45000) Debug.LogWarning($"[BuildOfficeInterior] Triangle budget exceeded ({tris} > 45000).");

        EditorSceneManager.MarkSceneDirty(scene);
        if (scene.path == ScenePath) EditorSceneManager.SaveScene(scene);
        Selection.activeGameObject = root;
        return root;
    }

    public static async Task<bool> Export(GameObject root)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ExportPath));
        var exportSettings = new ExportSettings
        {
            Format = GltfFormat.Binary,
            FileConflictResolution = FileConflictResolution.Overwrite,
            ComponentMask = ComponentType.Mesh, // lighting is supplied by the web app
        };
        var goSettings = new GameObjectExportSettings
        {
            OnlyActiveInHierarchy = true,
            DisabledComponents = false,
        };
        var export = new GameObjectExport(exportSettings, goSettings);
        if (!export.AddScene(new[] { root }, RootName))
            Debug.LogWarning("[BuildOfficeInterior] AddScene reported problems.");

        // forceSync: Unity doesn't pump async continuations in Edit Mode (no Draco here, so sync is fine;
        // Draco compression is applied later by gltf-transform in the web project).
        var ok = await export.SaveToFileAndDispose(ExportPath, true);
        if (ok && File.Exists(ExportPath))
        {
            var size = new FileInfo(ExportPath).Length;
            Debug.Log($"[BuildOfficeInterior] Exported {ExportPath} ({size / 1024f / 1024f:F2} MB)");
            return true;
        }
        Debug.LogError($"[BuildOfficeInterior] Export to {ExportPath} failed.");
        return false;
    }

    // ------------------------------------------------------------------ scene / assets

    static Scene PrepareScene()
    {
        var scene = SceneManager.GetSceneByPath(ScenePath);
        if (scene.IsValid() && scene.isLoaded) { SceneManager.SetActiveScene(scene); return scene; }
        if (File.Exists(ScenePath))
        {
            scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Additive);
            SceneManager.SetActiveScene(scene);
            return scene;
        }
        var active = SceneManager.GetActiveScene();
        if (string.IsNullOrEmpty(active.path))
        {
            // An untitled scene can't coexist with another new one: reuse it if it's empty-ish.
            if (!active.isDirty)
                scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            else
                return active;
        }
        else
        {
            scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
        }
        EditorSceneManager.SaveScene(scene, ScenePath);
        SceneManager.SetActiveScene(scene);
        return scene;
    }

    static void EnsureFolder(string path)
    {
        if (AssetDatabase.IsValidFolder(path)) return;
        var parent = Path.GetDirectoryName(path).Replace('\\', '/');
        EnsureFolder(parent);
        AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
    }

    static void CreateMeshes()
    {
        s_Cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
        s_Cyl = SaveMesh(MakeCylinder(14), "Cylinder14");
        s_Ball = SaveMesh(MakeBall(8, 6), "LowBall");
    }

    static Mesh SaveMesh(Mesh m, string name)
    {
        EnsureFolder(AssetDir + "/Meshes");
        var path = $"{AssetDir}/Meshes/{name}.asset";
        AssetDatabase.DeleteAsset(path);
        m.name = name;
        AssetDatabase.CreateAsset(m, path);
        return m;
    }

    /// Unit cylinder: radius 0.5, height 1, centred (same as Unity's primitive) but 14 sides.
    static Mesh MakeCylinder(int seg)
    {
        var v = new List<Vector3>(); var n = new List<Vector3>(); var tri = new List<int>();
        for (int i = 0; i <= seg; i++)
        {
            float a = i * Mathf.PI * 2f / seg;
            var d = new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a));
            v.Add(d * 0.5f + Vector3.down * 0.5f); n.Add(d);
            v.Add(d * 0.5f + Vector3.up * 0.5f); n.Add(d);
        }
        for (int i = 0; i < seg; i++)
        {
            int b = i * 2;
            tri.AddRange(new[] { b, b + 1, b + 2, b + 1, b + 3, b + 2 });
        }
        foreach (var y in new[] { -0.5f, 0.5f })
        {
            int c = v.Count;
            v.Add(new Vector3(0, y, 0)); n.Add(new Vector3(0, Mathf.Sign(y), 0));
            for (int i = 0; i < seg; i++)
            {
                float a = i * Mathf.PI * 2f / seg;
                v.Add(new Vector3(Mathf.Cos(a) * 0.5f, y, Mathf.Sin(a) * 0.5f)); n.Add(new Vector3(0, Mathf.Sign(y), 0));
            }
            for (int i = 0; i < seg; i++)
            {
                int a0 = c + 1 + i, a1 = c + 1 + (i + 1) % seg;
                if (y > 0) tri.AddRange(new[] { c, a1, a0 }); else tri.AddRange(new[] { c, a0, a1 });
            }
        }
        var m = new Mesh();
        m.SetVertices(v); m.SetNormals(n); m.SetTriangles(tri, 0);
        m.RecalculateBounds();
        return m;
    }

    /// Low-poly UV sphere, diameter 1.
    static Mesh MakeBall(int lon, int lat)
    {
        var v = new List<Vector3>(); var tri = new List<int>();
        for (int y = 0; y <= lat; y++)
        {
            float p = Mathf.PI * y / lat;
            for (int x = 0; x <= lon; x++)
            {
                float a = Mathf.PI * 2f * x / lon;
                v.Add(new Vector3(Mathf.Sin(p) * Mathf.Cos(a), Mathf.Cos(p), Mathf.Sin(p) * Mathf.Sin(a)) * 0.5f);
            }
        }
        for (int y = 0; y < lat; y++)
            for (int x = 0; x < lon; x++)
            {
                int i0 = y * (lon + 1) + x, i1 = i0 + lon + 1;
                if (y != 0) tri.AddRange(new[] { i0, i0 + 1, i1 });
                if (y != lat - 1) tri.AddRange(new[] { i0 + 1, i1 + 1, i1 });
            }
        // Analytic normals (pole vertices are shared by degenerate rows; avoid zero-length normals).
        var n = new List<Vector3>(v.Count);
        foreach (var p in v) n.Add(p.normalized);
        var m = new Mesh();
        m.SetVertices(v); m.SetNormals(n); m.SetTriangles(tri, 0);
        m.RecalculateBounds();
        return m;
    }

    static void CreateMaterials()
    {
        var dir = AssetDir + "/Materials";
        AssetDatabase.DeleteAsset(dir);
        EnsureFolder(dir);
        s_Mats = new Dictionary<string, Material>();

        // name, colour (sRGB hex), smoothness, metallic
        Mat("Concrete", "#B9B7B2", 0.55f, 0f);      // polished concrete
        Mat("WoodFloor", "#A9784C", 0.45f, 0f);
        Mat("TileFloor", "#D9D6CF", 0.6f, 0f);
        Mat("Drywall", "#EEEDEA", 0.15f, 0f);
        Mat("ExteriorWall", "#E4E1DA", 0.2f, 0f);
        Mat("AccentWall", "#2F4A5A", 0.2f, 0f);
        Mat("Aluminium", "#9DA3A8", 0.7f, 0.9f);
        Mat("DarkMetal", "#2B2D30", 0.55f, 0.8f);
        Mat("Chrome", "#D8DCDF", 0.9f, 1f);
        Mat("CeilingPanel", "#F4F4F1", 0.05f, 0f);
        Mat("CeilingBacking", "#3A3C40", 0.1f, 0f);
        Mat("LightWood", "#C8A27A", 0.4f, 0f);
        Mat("Walnut", "#5E3E2A", 0.5f, 0f);
        Mat("WhiteLaminate", "#F1F1EE", 0.5f, 0f);
        Mat("Quartz", "#E9E7E2", 0.8f, 0f);
        Mat("Fabric_Charcoal", "#3B3F45", 0.1f, 0f);
        Mat("Fabric_Teal", "#2E7D7A", 0.1f, 0f);
        Mat("Fabric_Mustard", "#C9962E", 0.1f, 0f);
        Mat("Fabric_Grey", "#8C9096", 0.1f, 0f);
        Mat("Leather_Cognac", "#8A4B2A", 0.45f, 0f);
        Mat("Plastic_Black", "#1C1D1F", 0.45f, 0f);
        Mat("Plastic_White", "#E6E7E8", 0.5f, 0f);
        Mat("Ceramic_White", "#ECEAE6", 0.75f, 0f);
        Mat("Ceramic_Charcoal", "#34363A", 0.6f, 0f);
        Mat("Soil", "#3B2A1E", 0.0f, 0f);
        Mat("Leaf_Dark", "#2F6B35", 0.3f, 0f);
        Mat("Leaf_Light", "#4E9446", 0.3f, 0f);
        Mat("Rug_Grey", "#6E7276", 0.0f, 0f);
        Mat("Rug_Blue", "#3D5873", 0.0f, 0f);
        Mat("Cabinet_Sage", "#8FA597", 0.4f, 0f);
        Mat("Whiteboard", "#FAFAFA", 0.9f, 0f);
        Mat("Marker_Red", "#C8352E", 0.4f, 0f);
        Mat("Marker_Blue", "#2E5BC8", 0.4f, 0f);
        Mat("Marker_Green", "#2E9E52", 0.4f, 0f);
        Mat("Book_A", "#9C3B32", 0.3f, 0f);
        Mat("Book_B", "#2F5C8A", 0.3f, 0f);
        Mat("Book_C", "#D7C49E", 0.3f, 0f);
        Mat("Book_D", "#3E6B4A", 0.3f, 0f);

        Glass("Glass", "#BFD9E6", 0.22f);
        Glass("GlassFrosted", "#E8F0F3", 0.55f);

        Emissive("LightStrip", "#FFF7EA", 2.0f);
        Emissive("ScreenBlue", "#2E6FD1", 1.0f, "#0B1A2E");
        Emissive("ScreenPresentation", "#3D8BDB", 1.0f, "#10223A");
        Emissive("SignGlow", "#7FE3FF", 1.6f, "#0E3442");
        Emissive("LampWarm", "#FFD9A0", 1.4f);
        Emissive("AccentGlow", "#7FE3FF", 1.2f, "#0E3442");
        AssetDatabase.SaveAssets();
    }

    static Color Hex(string h) { ColorUtility.TryParseHtmlString(h, out var c); return c; }

    static Material NewLit(string name)
    {
        var shader = Shader.Find("Universal Render Pipeline/Lit");
        var m = new Material(shader) { name = name };
        s_Mats[name] = m;
        return m;
    }

    static void SaveMat(Material m) => AssetDatabase.CreateAsset(m, $"{AssetDir}/Materials/{m.name}.mat");

    static void Mat(string name, string hex, float smooth, float metal)
    {
        var m = NewLit(name);
        m.SetColor("_BaseColor", Hex(hex));
        m.SetFloat("_Smoothness", smooth);
        m.SetFloat("_Metallic", metal);
        SaveMat(m);
    }

    static void Glass(string name, string hex, float alpha)
    {
        var m = NewLit(name);
        var c = Hex(hex); c.a = alpha;
        m.SetColor("_BaseColor", c);
        m.SetFloat("_Smoothness", 0.95f);
        m.SetFloat("_Metallic", 0f);
        m.SetFloat("_Surface", 1f);
        m.SetFloat("_Blend", 0f);
        m.SetOverrideTag("RenderType", "Transparent");
        m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
        m.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
        m.SetFloat("_SrcBlendAlpha", (float)BlendMode.One);
        m.SetFloat("_DstBlendAlpha", (float)BlendMode.OneMinusSrcAlpha);
        m.SetFloat("_ZWrite", 0f);
        m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        m.renderQueue = (int)RenderQueue.Transparent;
        SaveMat(m);
    }

    static void Emissive(string name, string emitHex, float intensity, string baseHex = null)
    {
        var m = NewLit(name);
        m.SetColor("_BaseColor", Hex(baseHex ?? emitHex));
        m.SetFloat("_Smoothness", 0.3f);
        m.SetFloat("_Metallic", 0f);
        SaveMat(m);
        // Enable emission after the asset import (URP's material validation can reset keywords).
        m.SetColor("_EmissionColor", Hex(emitHex) * intensity);
        m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
        m.EnableKeyword("_EMISSION");
        EditorUtility.SetDirty(m);
    }

    // ------------------------------------------------------------------ primitives

    static Transform Group(Transform parent, string name, Vector3 pos = default, float yaw = 0f)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = pos;
        go.transform.localRotation = Quaternion.Euler(0, yaw, 0);
        return go.transform;
    }

    static GameObject Part(Transform parent, string name, Mesh mesh, Vector3 pos, Vector3 scale, string mat, Vector3 euler = default)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = pos;
        go.transform.localRotation = Quaternion.Euler(euler);
        go.transform.localScale = scale;
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        go.AddComponent<MeshRenderer>().sharedMaterial = s_Mats[mat];
        return go;
    }

    static GameObject Box(Transform p, string n, Vector3 center, Vector3 size, string mat, float yaw = 0f)
        => Part(p, n, s_Cube, center, size, mat, new Vector3(0, yaw, 0));

    static GameObject BoxR(Transform p, string n, Vector3 center, Vector3 size, string mat, Vector3 euler)
        => Part(p, n, s_Cube, center, size, mat, euler);

    static GameObject Span(Transform p, string n, Vector3 min, Vector3 max, string mat)
        => Part(p, n, s_Cube, (min + max) * 0.5f, max - min, mat);

    static GameObject Cyl(Transform p, string n, Vector3 center, float diameter, float height, string mat)
        => Part(p, n, s_Cyl, center, new Vector3(diameter, height, diameter), mat);

    static GameObject Ball(Transform p, string n, Vector3 center, Vector3 size, string mat)
        => Part(p, n, s_Ball, center, size, mat);

    // ------------------------------------------------------------------ architecture

    enum Op { Door, Window, Entrance }

    struct Opening
    {
        public Op Kind; public float At; public float Width;
        public Opening(Op k, float at, float w) { Kind = k; At = at; Width = w; }
    }

    static Opening Door(float at) => new Opening(Op.Door, at, DoorW);
    static Opening Win(float at, float w) => new Opening(Op.Window, at, w);

    /// Builds a wall along the X axis (alongX) or Z axis from coordinate a to b, at fixed
    /// perpendicular coordinate c. Opening positions are given in world coordinates along the wall.
    static void Wall(Transform parent, string name, bool alongX, float c, float a, float b, float thick,
        string mat, bool glass, params Opening[] ops)
    {
        var g = Group(parent, name);
        var sorted = new List<Opening>(ops);
        sorted.Sort((x, y) => x.At.CompareTo(y.At));

        // Converts (along, y, across) into world space.
        Vector3 P(float along, float y, float across) => alongX ? new Vector3(along, y, c + across) : new Vector3(c + across, y, along);
        Vector3 S(float len, float h, float th) => alongX ? new Vector3(len, h, th) : new Vector3(th, h, len);

        void Solid(float s0, float s1, float y0, float y1, string m, float th, string n)
        {
            if (s1 - s0 < 0.001f || y1 - y0 < 0.001f) return;
            Box(g, n, P((s0 + s1) * 0.5f, (y0 + y1) * 0.5f, 0), S(s1 - s0, y1 - y0, th), m);
        }

        void GlassRun(float s0, float s1, float y0, float y1, string n)
        {
            if (s1 - s0 < 0.01f) return;
            Solid(s0, s1, y0, y0 + 0.06f, "Aluminium", thick, n + "_Track");
            Solid(s0, s1, y1 - 0.06f, y1, "Aluminium", thick, n + "_TopTrack");
            Solid(s0, s1, y0 + 0.06f, y1 - 0.06f, "Glass", 0.02f, n + "_Pane");
            int panes = Mathf.Max(1, Mathf.CeilToInt((s1 - s0) / 1.6f));
            for (int i = 0; i <= panes; i++)
            {
                float s = Mathf.Lerp(s0, s1, i / (float)panes);
                float half = 0.025f;
                Solid(Mathf.Max(s0, s - half), Mathf.Min(s1, s + half), y0 + 0.06f, y1 - 0.06f, "Aluminium", thick, n + "_Mullion" + i);
            }
        }

        float cursor = a;
        int idx = 0;
        foreach (var o in sorted)
        {
            float o0 = o.At - o.Width * 0.5f, o1 = o.At + o.Width * 0.5f;
            if (glass) GlassRun(cursor, o0, 0, H, "Glass" + idx);
            else Solid(cursor, o0, 0, H, mat, thick, "Seg" + idx);

            switch (o.Kind)
            {
                case Op.Door:
                    if (glass)
                    {
                        Solid(o0 - 0.05f, o0, 0, H, "Aluminium", thick, "DoorPostL" + idx);
                        Solid(o1, o1 + 0.05f, 0, H, "Aluminium", thick, "DoorPostR" + idx);
                        Solid(o0, o1, DoorH, DoorH + 0.06f, "Aluminium", thick, "Transom" + idx);
                        Solid(o0, o1, DoorH + 0.06f, H - 0.06f, "Glass", 0.02f, "TransomGlass" + idx);
                        Solid(o0, o1, H - 0.06f, H, "Aluminium", thick, "TopTrack" + idx);
                    }
                    else
                    {
                        Solid(o0, o1, DoorH, H, mat, thick, "Header" + idx);
                        // slim door-frame trims
                        Solid(o0, o0 + 0.04f, 0, DoorH, "Walnut", thick + 0.02f, "TrimL" + idx);
                        Solid(o1 - 0.04f, o1, 0, DoorH, "Walnut", thick + 0.02f, "TrimR" + idx);
                        Solid(o0, o1, DoorH - 0.04f, DoorH, "Walnut", thick + 0.02f, "TrimTop" + idx);
                    }
                    break;
                case Op.Window:
                    Solid(o0, o1, 0, 0.8f, mat, thick, "Sill" + idx);
                    Solid(o0 - 0.02f, o1 + 0.02f, 0.78f, 0.82f, "WhiteLaminate", thick + 0.08f, "SillBoard" + idx);
                    Solid(o0, o1, 2.7f, H, mat, thick, "Lintel" + idx);
                    Solid(o0, o1, 0.82f, 2.7f, "Glass", 0.03f, "Window" + idx);
                    Solid(o0, o1, 2.66f, 2.7f, "DarkMetal", 0.06f, "FrameTop" + idx);
                    Solid(o0, o0 + 0.05f, 0.82f, 2.7f, "DarkMetal", 0.06f, "FrameL" + idx);
                    Solid(o1 - 0.05f, o1, 0.82f, 2.7f, "DarkMetal", 0.06f, "FrameR" + idx);
                    Solid(o.At - 0.025f, o.At + 0.025f, 0.82f, 2.7f, "DarkMetal", 0.06f, "Mullion" + idx);
                    break;
                case Op.Entrance:
                    Solid(o0, o1, 2.5f, H, mat, thick, "EntranceHeader" + idx);
                    Solid(o0, o1, 2.44f, 2.5f, "DarkMetal", thick, "EntranceFrameTop" + idx);
                    Solid(o0, o0 + 0.06f, 0, 2.44f, "DarkMetal", thick, "EntranceFrameL" + idx);
                    Solid(o1 - 0.06f, o1, 0, 2.44f, "DarkMetal", thick, "EntranceFrameR" + idx);
                    Solid(o.At - 0.03f, o.At + 0.03f, 0, 2.44f, "DarkMetal", thick, "EntranceMeet" + idx);
                    Solid(o0 + 0.06f, o1 - 0.06f, 0, 2.44f, "Glass", 0.03f, "EntranceGlass" + idx);
                    // pull handles on the inside face
                    foreach (var s in new[] { o.At - 0.12f, o.At + 0.12f })
                        Box(g, "Handle" + idx, P(s, 1.05f, alongX ? 0.09f : -0.09f), S(0.03f, 0.6f, 0.03f), "Chrome");
                    break;
            }
            cursor = o1;
            idx++;
        }
        if (glass) GlassRun(cursor, b, 0, H, "Glass" + idx);
        else Solid(cursor, b, 0, H, mat, thick, "Seg" + idx);
    }

    static void BuildArchitecture(Transform t)
    {
        var floors = Group(t, "Floors");
        Span(floors, "Floor_Front_Concrete", new Vector3(-9.1f, -0.1f, -7.1f), new Vector3(9.1f, 0, 0), "Concrete");
        Span(floors, "Floor_Conference_Wood", new Vector3(-9.1f, -0.1f, 0), new Vector3(-1f, 0, 7.1f), "WoodFloor");
        Span(floors, "Floor_Cabin_Wood", new Vector3(-1f, -0.1f, 0), new Vector3(4.5f, 0, 7.1f), "WoodFloor");
        Span(floors, "Floor_Pantry_Tile", new Vector3(4.5f, -0.1f, 0), new Vector3(9.1f, 0, 7.1f), "TileFloor");

        var ext = Group(t, "ExteriorWalls");
        const float et = 0.2f;
        // South façade: reception entrance + large glazing bays
        Wall(ext, "Wall_South", true, -7f, -9.1f, 9.1f, et, "ExteriorWall", false,
            Win(-8.2f, 1.2f), new Opening(Op.Entrance, -6.0f, 1.8f), Win(-3.6f, 2.2f),
            Win(0f, 2.6f), Win(3.4f, 2.6f), Win(6.8f, 2.6f));
        Wall(ext, "Wall_East", false, 9f, -7.1f, 7.1f, et, "ExteriorWall", false,
            Win(-5.2f, 2.4f), Win(-1.8f, 2.4f), Win(1.8f, 2.4f));
        Wall(ext, "Wall_North", true, 7f, -9.1f, 9.1f, et, "ExteriorWall", false,
            Win(1.75f, 2.8f));
        Wall(ext, "Wall_West", false, -9f, -7.1f, 7.1f, et, "ExteriorWall", false);

        var inner = Group(t, "InteriorWalls");
        const float it = 0.12f;
        // Glass conference front + drywall for cabin/pantry along Z = 0
        Wall(inner, "Partition_Conference_Glass", true, 0f, -8.9f, -1f, it, null, true, Door(-4f));
        Wall(inner, "Partition_Cabin_Pantry", true, 0f, -1f, 8.9f, it, "Drywall", false, Door(1.0f), Door(7.0f));
        // Glass divider between reception and workstation hub
        Wall(inner, "Partition_Reception_Glass", false, -2f, -6.9f, -0.06f, it, null, true, Door(-2.5f));
        // Drywall between conference and cabin, and cabin/pantry (with connecting door)
        Wall(inner, "Partition_Conference_Cabin", false, -1f, 0.06f, 6.9f, it, "Drywall", false);
        Wall(inner, "Partition_Cabin_Pantry_Side", false, 4.5f, 0.06f, 6.9f, it, "Drywall", false, Door(1.6f));

        // Reception accent wall behind the sign
        Span(t, "AccentWall_Reception", new Vector3(-8.9f, 0, -5.2f), new Vector3(-8.86f, H, -1.8f), "AccentWall");
        // Skirting along the glass partitions is provided by the tracks.
    }

    static void BuildCeiling(Transform t)
    {
        Span(t, "CeilingBacking", new Vector3(-9f, H, -7f), new Vector3(9f, H + 0.08f, 7f), "CeilingBacking");
        const float panel = 1.2f, stripW = 0.2f, gap = 0.03f;
        float z = -6.9f;
        int row = 0;
        while (z < 6.9f - 0.05f)
        {
            bool strip = row % 3 == 2;
            float w = Mathf.Min(strip ? stripW : panel, 6.9f - z);
            float zc = z + w * 0.5f;
            if (strip)
            {
                // Recessed emissive light strip: 3 cm above the panel underside.
                Box(t, "LightStrip_" + row, new Vector3(0, 3.165f, zc), new Vector3(17.6f, 0.03f, 0.1f), "LightStrip");
            }
            else
            {
                for (float x = -8.9f; x < 8.9f - 0.05f; x += panel)
                {
                    float pw = Mathf.Min(panel, 8.9f - x);
                    Box(t, "Panel", new Vector3(x + pw * 0.5f, 3.14f, zc), new Vector3(pw - gap, 0.04f, w - gap), "CeilingPanel");
                }
            }
            z += w;
            row++;
        }
    }

    // ------------------------------------------------------------------ furniture kit

    /// Swivel office chair; the sitter faces local +Z.
    static void OfficeChair(Transform p, string n, Vector3 pos, float yaw, string fabric)
    {
        var g = Group(p, n, pos, yaw);
        for (int i = 0; i < 5; i++)
        {
            float a = i * 72f;
            var d = Quaternion.Euler(0, a, 0) * Vector3.forward;
            Box(g, "Leg" + i, d * 0.16f + Vector3.up * 0.06f, new Vector3(0.05f, 0.04f, 0.32f), "Plastic_Black", a);
        }
        Cyl(g, "GasLift", new Vector3(0, 0.27f, 0), 0.06f, 0.38f, "Chrome");
        Box(g, "Seat", new Vector3(0, 0.49f, 0.02f), new Vector3(0.5f, 0.08f, 0.48f), fabric);
        Box(g, "BackSpine", new Vector3(0, 0.62f, -0.24f), new Vector3(0.06f, 0.26f, 0.04f), "Plastic_Black");
        BoxR(g, "Back", new Vector3(0, 0.88f, -0.26f), new Vector3(0.46f, 0.52f, 0.06f), fabric, new Vector3(-8f, 0, 0));
        foreach (var s in new[] { -1f, 1f })
        {
            Box(g, "ArmPost", new Vector3(0.26f * s, 0.6f, 0), new Vector3(0.04f, 0.18f, 0.04f), "Plastic_Black");
            Box(g, "ArmPad", new Vector3(0.26f * s, 0.7f, 0.02f), new Vector3(0.06f, 0.03f, 0.28f), "Plastic_Black");
        }
    }

    /// Flat-panel monitor on a stand; the screen faces local -Z. pos = base on the surface.
    static void Monitor(Transform p, string n, Vector3 pos, float yaw, float width = 0.56f)
    {
        var g = Group(p, n, pos, yaw);
        float h = width * 0.6f;
        Box(g, "Base", new Vector3(0, 0.008f, 0.04f), new Vector3(0.22f, 0.016f, 0.16f), "DarkMetal");
        Box(g, "Neck", new Vector3(0, 0.17f, 0.05f), new Vector3(0.04f, 0.32f, 0.025f), "DarkMetal");
        Box(g, "Bezel", new Vector3(0, 0.12f + h * 0.5f + 0.06f, 0.02f), new Vector3(width, h, 0.025f), "Plastic_Black");
        Box(g, "Screen", new Vector3(0, 0.12f + h * 0.5f + 0.06f, 0.0f), new Vector3(width - 0.03f, h - 0.03f, 0.012f), "ScreenBlue");
    }

    static void DeskLamp(Transform p, string n, Vector3 pos, float yaw)
    {
        var g = Group(p, n, pos, yaw);
        Cyl(g, "Base", new Vector3(0, 0.012f, 0), 0.14f, 0.024f, "DarkMetal");
        BoxR(g, "Arm1", new Vector3(0, 0.2f, 0.04f), new Vector3(0.02f, 0.38f, 0.02f), "DarkMetal", new Vector3(12f, 0, 0));
        BoxR(g, "Arm2", new Vector3(0, 0.4f, -0.08f), new Vector3(0.02f, 0.02f, 0.3f), "DarkMetal", new Vector3(-15f, 0, 0));
        Cyl(g, "Head", new Vector3(0, 0.36f, -0.22f), 0.11f, 0.06f, "DarkMetal");
        Cyl(g, "Bulb", new Vector3(0, 0.328f, -0.22f), 0.08f, 0.006f, "LampWarm");
    }

    /// Workstation desk: user sits at local -Z, monitors at the back facing them.
    static void Workstation(Transform p, string n, Vector3 pos, float yaw, string chairFabric, bool lamp)
    {
        var g = Group(p, n, pos, yaw);
        Box(g, "Top", new Vector3(0, 0.73f, 0), new Vector3(1.3f, 0.035f, 0.75f), "WhiteLaminate");
        foreach (var s in new[] { -1f, 1f })
            Box(g, "LegPanel", new Vector3(0.62f * s, 0.356f, 0), new Vector3(0.04f, 0.712f, 0.7f), "Aluminium");
        Box(g, "Modesty", new Vector3(0, 0.5f, 0.3f), new Vector3(1.2f, 0.35f, 0.02f), "Aluminium");
        Box(g, "Pedestal", new Vector3(0.36f, 0.29f, 0.08f), new Vector3(0.4f, 0.56f, 0.5f), "WhiteLaminate");
        Monitor(g, "MonitorL", new Vector3(-0.3f, 0.748f, 0.2f), 10f);
        Monitor(g, "MonitorR", new Vector3(0.3f, 0.748f, 0.2f), -10f);
        Box(g, "Keyboard", new Vector3(0, 0.758f, -0.12f), new Vector3(0.44f, 0.02f, 0.14f), "Plastic_Black");
        Box(g, "Mouse", new Vector3(0.33f, 0.758f, -0.12f), new Vector3(0.06f, 0.025f, 0.1f), "Plastic_Black");
        if (lamp) DeskLamp(g, "DeskLamp", new Vector3(-0.53f, 0.748f, 0.15f), 20f);
        OfficeChair(g, "Chair", new Vector3(0, 0, -0.68f), 0f, chairFabric);
    }

    static void Plant(Transform p, string n, Vector3 pos, float scale = 1f, string pot = "Ceramic_White")
    {
        var g = Group(p, n, pos);
        g.localScale = Vector3.one * scale;
        Cyl(g, "Pot", new Vector3(0, 0.23f, 0), 0.42f, 0.46f, pot);
        Cyl(g, "Soil", new Vector3(0, 0.455f, 0), 0.38f, 0.02f, "Soil");
        Cyl(g, "Stem", new Vector3(0, 0.7f, 0), 0.035f, 0.5f, "Walnut");
        Ball(g, "Leaves1", new Vector3(0, 1.05f, 0), new Vector3(0.62f, 0.55f, 0.62f), "Leaf_Dark");
        Ball(g, "Leaves2", new Vector3(0.14f, 1.28f, 0.06f), new Vector3(0.42f, 0.42f, 0.42f), "Leaf_Light");
        Ball(g, "Leaves3", new Vector3(-0.12f, 0.86f, -0.1f), new Vector3(0.44f, 0.36f, 0.44f), "Leaf_Light");
    }

    /// Sofa / armchair: sitter faces local +Z.
    static void Sofa(Transform p, string n, Vector3 pos, float yaw, float width, string fabric)
    {
        var g = Group(p, n, pos, yaw);
        float w = width;
        Box(g, "Base", new Vector3(0, 0.22f, 0), new Vector3(w, 0.26f, 0.85f), fabric);
        int cushions = w > 1.2f ? 2 : 1;
        float cw = (w - 0.36f) / cushions;
        for (int i = 0; i < cushions; i++)
            Box(g, "Cushion" + i, new Vector3(-w * 0.5f + 0.18f + cw * (i + 0.5f), 0.41f, 0.06f), new Vector3(cw - 0.02f, 0.13f, 0.68f), fabric);
        Box(g, "Back", new Vector3(0, 0.62f, -0.33f), new Vector3(w, 0.55f, 0.2f), fabric);
        foreach (var s in new[] { -1f, 1f })
        {
            Box(g, "Arm", new Vector3((w * 0.5f - 0.09f) * s, 0.42f, 0), new Vector3(0.18f, 0.42f, 0.85f), fabric);
            Box(g, "LegF", new Vector3((w * 0.5f - 0.08f) * s, 0.045f, 0.34f), new Vector3(0.05f, 0.09f, 0.05f), "Walnut");
            Box(g, "LegB", new Vector3((w * 0.5f - 0.08f) * s, 0.045f, -0.34f), new Vector3(0.05f, 0.09f, 0.05f), "Walnut");
        }
    }

    static void SimpleChair(Transform p, string n, Vector3 pos, float yaw, string seat)
    {
        var g = Group(p, n, pos, yaw);
        Box(g, "Seat", new Vector3(0, 0.46f, 0), new Vector3(0.44f, 0.04f, 0.44f), seat);
        Box(g, "Back", new Vector3(0, 0.72f, -0.2f), new Vector3(0.42f, 0.3f, 0.03f), seat);
        foreach (var sx in new[] { -1f, 1f })
            foreach (var sz in new[] { -1f, 1f })
                Box(g, "Leg", new Vector3(0.19f * sx, 0.22f, 0.19f * sz), new Vector3(0.03f, 0.44f, 0.03f), "DarkMetal");
    }

    /// Emissive stroke used for signage; (u,v) are viewer-space coordinates on a panel whose
    /// front faces local +Z, so u is mirrored into local -X.
    static void Stroke(Transform g, float u0, float v0, float u1, float v1, float w, float z, string mat)
    {
        float du = u1 - u0, dv = v1 - v0;
        float len = Mathf.Sqrt(du * du + dv * dv) + w;
        float ang = Mathf.Atan2(dv, -du) * Mathf.Rad2Deg;
        BoxR(g, "Stroke", new Vector3(-(u0 + u1) * 0.5f, (v0 + v1) * 0.5f, z), new Vector3(len, w, 0.03f), mat, new Vector3(0, 0, ang));
    }

    // ------------------------------------------------------------------ zones

    static void BuildReception(Transform t)
    {
        // Curved reception counter, concave toward the west wall, visitors approach from the east.
        var c = new Vector3(-7.0f, 0, -3.5f);
        var counter = Group(t, "ReceptionCounter");
        const int seg = 10;
        const float a0 = -75f, a1 = 75f;
        float da = (a1 - a0) / seg;
        for (int i = 0; i < seg; i++)
        {
            float a = (a0 + da * (i + 0.5f)) * Mathf.Deg2Rad;
            var dir = new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a));
            float yaw = -a * Mathf.Rad2Deg;
            float chord(float r) => 2f * r * Mathf.Sin(da * 0.5f * Mathf.Deg2Rad) + 0.02f;
            Box(counter, "Front" + i, c + dir * 1.3f + Vector3.up * 0.525f, new Vector3(0.24f, 1.05f, chord(1.3f)), "WhiteLaminate", yaw);
            Box(counter, "Top" + i, c + dir * 1.32f + Vector3.up * 1.07f, new Vector3(0.4f, 0.04f, chord(1.5f) + 0.02f), "Walnut", yaw);
            Box(counter, "Desk" + i, c + dir * 0.98f + Vector3.up * 0.74f, new Vector3(0.44f, 0.035f, chord(0.98f)), "Quartz", yaw);
            Box(counter, "Glow" + i, c + dir * 1.43f + Vector3.up * 0.06f, new Vector3(0.02f, 0.04f, chord(1.43f)), "AccentGlow", yaw);
        }
        foreach (var deg in new[] { -13f, 13f })
        {
            float a = deg * Mathf.Deg2Rad;
            var pos = c + new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a)) * 1.0f + Vector3.up * 0.758f;
            Monitor(counter, "Monitor" + (deg < 0 ? "L" : "R"), pos, 90f - deg);
        }
        Box(counter, "Keyboard", c + new Vector3(0.8f, 0.767f, 0), new Vector3(0.14f, 0.02f, 0.44f), "Plastic_Black");
        OfficeChair(counter, "ReceptionistChair", c + new Vector3(0.15f, 0, 0), 90f, "Fabric_Charcoal");

        // Company wall sign (backlit "NOVA") on the west accent wall.
        var sign = Group(t, "CompanySign", new Vector3(-8.86f, 0, -3.5f), 90f);
        Box(sign, "Backer", new Vector3(0, 2.05f, 0.02f), new Vector3(2.5f, 0.85f, 0.04f), "Walnut");
        const float lh = 0.42f, lw = 0.32f, sw = 0.06f, zf = 0.055f, by = 1.86f;
        float x = -0.95f;
        // N
        Stroke(sign, x, by, x, by + lh, sw, zf, "SignGlow");
        Stroke(sign, x + lw, by, x + lw, by + lh, sw, zf, "SignGlow");
        Stroke(sign, x, by + lh, x + lw, by, sw, zf, "SignGlow");
        x += 0.5f;
        // O
        Stroke(sign, x, by, x + lw, by, sw, zf, "SignGlow");
        Stroke(sign, x, by + lh, x + lw, by + lh, sw, zf, "SignGlow");
        Stroke(sign, x, by, x, by + lh, sw, zf, "SignGlow");
        Stroke(sign, x + lw, by, x + lw, by + lh, sw, zf, "SignGlow");
        x += 0.5f;
        // V
        Stroke(sign, x, by + lh, x + lw * 0.5f, by, sw, zf, "SignGlow");
        Stroke(sign, x + lw * 0.5f, by, x + lw, by + lh, sw, zf, "SignGlow");
        x += 0.5f;
        // A
        Stroke(sign, x, by, x + lw * 0.5f, by + lh, sw, zf, "SignGlow");
        Stroke(sign, x + lw * 0.5f, by + lh, x + lw, by, sw, zf, "SignGlow");
        Stroke(sign, x + lw * 0.22f, by + lh * 0.42f, x + lw * 0.78f, by + lh * 0.42f, sw, zf, "SignGlow");
        Stroke(sign, -0.95f, by - 0.12f, 0.87f, by - 0.12f, 0.015f, zf, "SignGlow");

        // Lounge
        var lounge = Group(t, "Lounge");
        Span(lounge, "Rug", new Vector3(-4.7f, 0, -6.6f), new Vector3(-2.2f, 0.01f, -4.5f), "Rug_Grey");
        Sofa(lounge, "Sofa", new Vector3(-3.4f, 0, -6.35f), 0f, 2.0f, "Fabric_Teal");
        Sofa(lounge, "LoungeArmchair", new Vector3(-4.75f + 0.3f, 0, -5.05f), 90f, 0.9f, "Fabric_Mustard");
        var table = Group(lounge, "CoffeeTable", new Vector3(-3.3f, 0, -5.25f));
        Box(table, "Top", new Vector3(0, 0.4f, 0), new Vector3(1.1f, 0.04f, 0.6f), "Walnut");
        Box(table, "Shelf", new Vector3(0, 0.12f, 0), new Vector3(1.0f, 0.02f, 0.5f), "Walnut");
        foreach (var sx in new[] { -1f, 1f })
            foreach (var sz in new[] { -1f, 1f })
                Box(table, "Leg", new Vector3(0.5f * sx, 0.19f, 0.25f * sz), new Vector3(0.03f, 0.38f, 0.03f), "DarkMetal");
        Box(table, "Book", new Vector3(0.2f, 0.435f, 0.05f), new Vector3(0.28f, 0.03f, 0.2f), "Book_B", 12f);
        Cyl(table, "Vase", new Vector3(-0.25f, 0.5f, 0), 0.1f, 0.16f, "Ceramic_Charcoal");

        Plant(t, "Plant_EntranceL", new Vector3(-8.4f, 0, -6.4f), 1.1f);
        Plant(t, "Plant_Corner", new Vector3(-2.5f, 0, -0.55f), 1.0f, "Ceramic_Charcoal");
        Plant(t, "Plant_Sign", new Vector3(-8.45f, 0, -0.6f), 1.15f);
    }

    static void BuildWorkstations(Transform t)
    {
        string[] fabrics = { "Fabric_Charcoal", "Fabric_Teal", "Fabric_Grey" };
        // Two 3-desk pods with ~0.9m / 1.15m / 0.85m walkways (west, middle, east) so the
        // front and back aisles connect around both pods.
        foreach (var (name, cx) in new[] { ("PodA", 0.94f), ("PodB", 6.06f) })
        {
            var pod = Group(t, name, new Vector3(cx, 0, -3.6f));
            for (int i = 0; i < 3; i++)
                Workstation(pod, "Workstation" + (i + 1), new Vector3((i - 1) * 1.32f, 0, 0), 0f, fabrics[i], true);
            // Shared acoustic privacy screen along the back of the pod.
            Box(pod, "PrivacyScreen", new Vector3(0, 0.95f, 0.39f), new Vector3(3.94f, 0.42f, 0.03f), "Fabric_Grey");
            Box(pod, "ScreenRail", new Vector3(0, 1.165f, 0.39f), new Vector3(3.96f, 0.015f, 0.04f), "Aluminium");
        }
        // Storage credenza against the north partition (between the cabin and pantry doors)
        Box(t, "Credenza", new Vector3(4.0f, 0.37f, -0.32f), new Vector3(1.6f, 0.74f, 0.5f), "LightWood");
        Box(t, "Printer", new Vector3(4.3f, 0.9f, -0.32f), new Vector3(0.45f, 0.32f, 0.42f), "Plastic_White");
        Plant(t, "Plant_SE", new Vector3(8.4f, 0, -6.4f), 1.2f, "Ceramic_Charcoal");
        Plant(t, "Plant_NW", new Vector3(-1.4f, 0, -0.55f), 0.9f);
        Plant(t, "Plant_NE", new Vector3(8.45f, 0, -0.55f), 1.0f);
    }

    static void BuildConference(Transform t)
    {
        var table = Group(t, "ConferenceTable", new Vector3(-5f, 0, 3.6f));
        Box(table, "Top", new Vector3(0, 0.74f, 0), new Vector3(4.4f, 0.05f, 1.3f), "Walnut");
        foreach (var s in new[] { -1f, 1f })
            Box(table, "Pedestal", new Vector3(1.4f * s, 0.36f, 0), new Vector3(0.3f, 0.72f, 0.8f), "DarkMetal");
        Box(table, "TechStrip", new Vector3(0, 0.768f, 0), new Vector3(0.8f, 0.008f, 0.14f), "DarkMetal");
        Box(table, "Speakerphone", new Vector3(0.2f, 0.785f, 0), new Vector3(0.2f, 0.03f, 0.2f), "Plastic_Black", 45f);

        var chairs = Group(t, "Chairs");
        int k = 0;
        foreach (var x in new[] { -6.4f, -5f, -3.6f })
        {
            OfficeChair(chairs, "Chair" + (++k), new Vector3(x, 0, 2.55f), 0f, "Fabric_Charcoal");
            OfficeChair(chairs, "Chair" + (++k), new Vector3(x, 0, 4.65f), 180f, "Fabric_Charcoal");
        }
        OfficeChair(chairs, "Chair" + (++k), new Vector3(-7.75f, 0, 3.6f), 90f, "Fabric_Charcoal");
        OfficeChair(chairs, "Chair" + (++k), new Vector3(-2.25f, 0, 3.6f), -90f, "Fabric_Charcoal");

        // Wall-mounted presentation screen + credenza on the west wall.
        var screen = Group(t, "PresentationScreen", new Vector3(-8.9f, 0, 3.6f), 90f);
        Box(screen, "Bezel", new Vector3(0, 1.6f, 0.03f), new Vector3(2.4f, 1.4f, 0.05f), "Plastic_Black");
        Box(screen, "Display", new Vector3(0, 1.6f, 0.07f), new Vector3(2.32f, 1.32f, 0.02f), "ScreenPresentation");
        Box(screen, "Credenza", new Vector3(0, 0.33f, 0.23f), new Vector3(2.0f, 0.66f, 0.45f), "LightWood");
        Box(screen, "Camera", new Vector3(0, 2.36f, 0.06f), new Vector3(0.3f, 0.06f, 0.08f), "Plastic_Black");

        // Whiteboard on the north wall.
        var wb = Group(t, "Whiteboard", new Vector3(-5f, 0, 6.9f), 180f);
        Box(wb, "Frame", new Vector3(0, 1.5f, 0.015f), new Vector3(2.4f, 1.2f, 0.03f), "Aluminium");
        Box(wb, "Board", new Vector3(0, 1.5f, 0.038f), new Vector3(2.34f, 1.14f, 0.016f), "Whiteboard");
        Box(wb, "Tray", new Vector3(0, 0.89f, 0.06f), new Vector3(1.2f, 0.03f, 0.08f), "Aluminium");
        Box(wb, "MarkerR", new Vector3(-0.2f, 0.915f, 0.06f), new Vector3(0.13f, 0.02f, 0.02f), "Marker_Red");
        Box(wb, "MarkerB", new Vector3(0f, 0.915f, 0.06f), new Vector3(0.13f, 0.02f, 0.02f), "Marker_Blue");
        Box(wb, "MarkerG", new Vector3(0.2f, 0.915f, 0.06f), new Vector3(0.13f, 0.02f, 0.02f), "Marker_Green");
        // A sketched diagram
        Stroke(wb, -0.9f, 1.75f, -0.4f, 1.75f, 0.012f, 0.05f, "Marker_Blue");
        Stroke(wb, -0.4f, 1.75f, 0.1f, 1.45f, 0.012f, 0.05f, "Marker_Blue");
        Stroke(wb, 0.1f, 1.45f, 0.7f, 1.85f, 0.012f, 0.05f, "Marker_Green");
        Stroke(wb, -0.9f, 1.25f, 0.6f, 1.25f, 0.012f, 0.05f, "Marker_Red");

        Plant(t, "Plant_ConfNW", new Vector3(-8.4f, 0, 6.4f), 1.1f, "Ceramic_Charcoal");
        Plant(t, "Plant_ConfNE", new Vector3(-1.55f, 0, 6.4f), 0.95f);
    }

    static void BuildCabin(Transform t)
    {
        Span(t, "Rug", new Vector3(0.2f, 0, 3.2f), new Vector3(3.6f, 0.01f, 6.3f), "Rug_Blue");

        // Manager's L-desk: main desk facing south, return on the manager's right.
        var desk = Group(t, "ExecutiveLDesk", new Vector3(1.75f, 0, 4.9f));
        Box(desk, "Top", new Vector3(0, 0.74f, 0), new Vector3(2.0f, 0.05f, 0.85f), "Walnut");
        Box(desk, "PanelL", new Vector3(-0.97f, 0.36f, 0), new Vector3(0.05f, 0.72f, 0.8f), "Walnut");
        Box(desk, "Modesty", new Vector3(0, 0.45f, -0.38f), new Vector3(1.9f, 0.5f, 0.03f), "Walnut");
        Box(desk, "ReturnTop", new Vector3(0.7f, 0.74f, 1.075f), new Vector3(0.6f, 0.05f, 1.3f), "Walnut");
        Box(desk, "ReturnCabinet", new Vector3(0.7f, 0.36f, 1.075f), new Vector3(0.58f, 0.72f, 1.28f), "LightWood");
        Monitor(desk, "Monitor", new Vector3(-0.2f, 0.765f, 0.15f), 180f, 0.68f);
        Box(desk, "Keyboard", new Vector3(-0.2f, 0.775f, 0.32f), new Vector3(0.44f, 0.02f, 0.14f), "Plastic_Black");
        DeskLamp(desk, "DeskLamp", new Vector3(-0.8f, 0.765f, 0.1f), 200f);
        Box(desk, "Laptop", new Vector3(0.7f, 0.775f, 1.2f), new Vector3(0.34f, 0.02f, 0.24f), "Aluminium", 15f);
        OfficeChair(desk, "ManagerChair", new Vector3(-0.2f, 0, 0.95f), 180f, "Leather_Cognac");

        SimpleChair(t, "GuestChair1", new Vector3(1.2f, 0, 3.75f), 0f, "Fabric_Grey");
        SimpleChair(t, "GuestChair2", new Vector3(2.3f, 0, 3.75f), 0f, "Fabric_Grey");

        // Bookshelf against the conference partition, facing east.
        var shelf = Group(t, "Bookshelf", new Vector3(-0.94f, 0, 4.6f), 90f);
        const float sw = 2.2f, sh = 2.0f, sd = 0.35f;
        Box(shelf, "Back", new Vector3(0, sh * 0.5f, 0.01f), new Vector3(sw, sh, 0.02f), "Walnut");
        foreach (var s in new[] { -1f, 1f })
            Box(shelf, "Side", new Vector3((sw * 0.5f - 0.02f) * s, sh * 0.5f, sd * 0.5f), new Vector3(0.04f, sh, sd), "Walnut");
        var rnd = new System.Random(7);
        string[] books = { "Book_A", "Book_B", "Book_C", "Book_D" };
        for (int i = 0; i <= 5; i++)
        {
            float y = 0.02f + i * (sh - 0.04f) / 5f;
            Box(shelf, "Shelf" + i, new Vector3(0, y, sd * 0.5f), new Vector3(sw - 0.06f, 0.03f, sd), "Walnut");
            if (i == 5) break;
            float x = -sw * 0.5f + 0.08f;
            float limit = sw * 0.5f - 0.08f - (i % 2 == 0 ? 0.6f : 0f);
            while (x < limit)
            {
                float bw = 0.05f + (float)rnd.NextDouble() * 0.05f;
                float bh = 0.22f + (float)rnd.NextDouble() * 0.1f;
                Box(shelf, "Book", new Vector3(x + bw * 0.5f, y + 0.015f + bh * 0.5f, sd * 0.45f), new Vector3(bw - 0.005f, bh, 0.24f), books[rnd.Next(books.Length)]);
                x += bw;
                if (rnd.NextDouble() < 0.12) x += 0.12f;
            }
        }

        // Reading corner, kept clear of the cabin->pantry doorway (Z 0.9..2.3).
        Sofa(t, "Armchair", new Vector3(3.8f, 0, 3.0f), -90f, 0.95f, "Leather_Cognac");
        Cyl(t, "SideTable", new Vector3(3.95f, 0.25f, 3.85f), 0.45f, 0.5f, "Walnut");
        Plant(t, "Plant_Cabin", new Vector3(-0.45f, 0, 6.4f), 1.15f, "Ceramic_Charcoal");
    }

    static void BuildPantry(Transform t)
    {
        // Corner pantry along the north wall
        Box(t, "Fridge", new Vector3(4.98f, 1.0f, 6.5f), new Vector3(0.75f, 2.0f, 0.7f), "Aluminium");
        Box(t, "FridgeHandle", new Vector3(5.3f, 1.2f, 6.13f), new Vector3(0.03f, 0.7f, 0.03f), "DarkMetal");
        Box(t, "BaseCabinets", new Vector3(7.15f, 0.43f, 6.6f), new Vector3(3.5f, 0.86f, 0.6f), "Cabinet_Sage");
        Box(t, "Countertop", new Vector3(7.15f, 0.88f, 6.58f), new Vector3(3.54f, 0.04f, 0.66f), "Quartz");
        Box(t, "Splashback", new Vector3(7.15f, 1.2f, 6.88f), new Vector3(3.5f, 0.6f, 0.02f), "Ceramic_White");
        Box(t, "UpperCabinets", new Vector3(7.15f, 1.9f, 6.72f), new Vector3(3.5f, 0.7f, 0.35f), "Cabinet_Sage");
        Box(t, "UnderCabinetLight", new Vector3(7.15f, 1.54f, 6.6f), new Vector3(3.3f, 0.015f, 0.04f), "LampWarm");
        // Return along the east wall
        Box(t, "BaseCabinetsEast", new Vector3(8.6f, 0.43f, 5.25f), new Vector3(0.6f, 0.86f, 2.1f), "Cabinet_Sage");
        Box(t, "CountertopEast", new Vector3(8.58f, 0.88f, 5.25f), new Vector3(0.66f, 0.04f, 2.1f), "Quartz");

        Box(t, "Sink", new Vector3(6.3f, 0.903f, 6.55f), new Vector3(0.5f, 0.01f, 0.38f), "DarkMetal");
        Cyl(t, "Faucet", new Vector3(6.3f, 1.05f, 6.8f), 0.03f, 0.3f, "Chrome");
        Box(t, "FaucetSpout", new Vector3(6.3f, 1.19f, 6.72f), new Vector3(0.03f, 0.03f, 0.16f), "Chrome");

        var coffee = Group(t, "CoffeeStation", new Vector3(7.7f, 0.9f, 6.6f));
        Box(coffee, "Body", new Vector3(0, 0.22f, 0.05f), new Vector3(0.32f, 0.44f, 0.38f), "DarkMetal");
        Box(coffee, "Head", new Vector3(0, 0.36f, -0.17f), new Vector3(0.22f, 0.08f, 0.1f), "Chrome");
        Box(coffee, "DripTray", new Vector3(0, 0.02f, -0.18f), new Vector3(0.24f, 0.03f, 0.12f), "Chrome");
        Box(coffee, "Display", new Vector3(0.1f, 0.38f, -0.15f), new Vector3(0.06f, 0.04f, 0.02f), "AccentGlow");
        Cyl(coffee, "Cup", new Vector3(0, 0.08f, -0.18f), 0.08f, 0.09f, "Ceramic_White");
        Cyl(coffee, "Grinder", new Vector3(0.36f, 0.16f, 0.05f), 0.16f, 0.32f, "Ceramic_Charcoal");
        for (int i = 0; i < 3; i++)
            Cyl(coffee, "MugStack" + i, new Vector3(-0.38f, 0.045f + i * 0.09f, 0.0f), 0.09f, 0.09f, "Ceramic_White");
        Box(t, "Microwave", new Vector3(8.62f, 1.06f, 4.75f), new Vector3(0.4f, 0.3f, 0.5f), "Plastic_Black");
        Cyl(t, "Kettle", new Vector3(8.6f, 1.0f, 5.6f), 0.16f, 0.2f, "Chrome");
        Cyl(t, "FruitBowl", new Vector3(8.6f, 0.93f, 6.05f), 0.28f, 0.06f, "Ceramic_White");

        // Bistro table + chairs
        var bistro = Group(t, "BistroTable", new Vector3(6.6f, 0, 3.4f));
        Cyl(bistro, "Top", new Vector3(0, 0.74f, 0), 0.8f, 0.03f, "Quartz");
        Cyl(bistro, "Pole", new Vector3(0, 0.37f, 0), 0.06f, 0.72f, "DarkMetal");
        Cyl(bistro, "Base", new Vector3(0, 0.015f, 0), 0.5f, 0.03f, "DarkMetal");
        SimpleChair(t, "BistroChair1", new Vector3(6.6f, 0, 2.75f), 0f, "LightWood");
        SimpleChair(t, "BistroChair2", new Vector3(6.6f, 0, 4.05f), 180f, "LightWood");
        SimpleChair(t, "BistroChair3", new Vector3(7.25f, 0, 3.4f), -90f, "LightWood");
        Plant(t, "Plant_Pantry", new Vector3(8.45f, 0, 0.55f), 1.0f);
    }

    static void BuildWaypoints(Transform t)
    {
        void Spawn(string n, float x, float z, float yaw)
        {
            var g = Group(t, n, new Vector3(x, EyeY, z), yaw);
            g.gameObject.name = n;
        }
        Spawn("Spawn_Reception", -4.6f, -3.0f, -90f);
        Spawn("Spawn_Workstations", 3.4f, -5.8f, 0f);
        Spawn("Spawn_Conference", -4.0f, 1.2f, -35f);
        Spawn("Spawn_Cabin", 1.0f, 1.5f, 15f);
        Spawn("Spawn_Pantry", 6.0f, 1.2f, 20f);
    }

    static void BuildEditorLighting(Scene scene)
    {
        // Editor-only preview lighting (not exported; the web app has its own rig).
        var root = new GameObject("OfficeLighting");
        SceneManager.MoveGameObjectToScene(root, scene);
        var sun = new GameObject("Sun").AddComponent<Light>();
        sun.transform.SetParent(root.transform, false);
        sun.type = LightType.Directional;
        sun.intensity = 1.1f;
        sun.shadows = LightShadows.None;
        sun.transform.rotation = Quaternion.Euler(50, -30, 0);
        RenderSettings.ambientMode = AmbientMode.Trilight;
        RenderSettings.ambientSkyColor = new Color(0.85f, 0.88f, 0.92f);
        RenderSettings.ambientEquatorColor = new Color(0.6f, 0.6f, 0.6f);
        RenderSettings.ambientGroundColor = new Color(0.35f, 0.33f, 0.3f);
        var camGo = new GameObject("PreviewCamera");
        camGo.transform.SetParent(root.transform, false);
        camGo.AddComponent<Camera>();
        camGo.transform.position = new Vector3(-4.6f, EyeY, -3.0f);
        camGo.transform.rotation = Quaternion.Euler(5, -60, 0);
    }
}
