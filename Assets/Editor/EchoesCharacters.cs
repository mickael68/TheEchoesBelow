using System.IO;
using System.Linq;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

/// <summary>
/// Prépare les personnages Meshy (FBX riggé, squelette Mixamo, textures intégrées) :
/// rig Humanoid, textures extraites dans Textures/, matériau URP Lit (couleur, normal map,
/// carte métal/brillance fabriquée à partir des cartes metallic et roughness).
/// Un personnage = un dossier de Assets/Models/Characters contenant un FBX dont le nom contient "rigged".
/// Les animations Mixamo (FBX "Without Skin") se rangent dans Assets/Models/Characters/Animations.
/// </summary>
public static class EchoesCharacters
{
    public const string Root = "Assets/Models/Characters";
    public const string AnimDir = Root + "/Animations";
    public const string ControllerPath = AnimDir + "/Humain.controller";

    /// Taille voulue de chaque personnage (dossier → mètres).
    public static readonly Dictionary<string, float> Heights = new Dictionary<string, float>
    {
        ["Concierge"] = 1.80f, ["Responsable"] = 1.68f,
    };

    [MenuItem("The Echoes Below/Préparer les personnages")]
    public static void PrepareAllMenu()
    {
        int n = 0;
        foreach (var dir in Directory.GetDirectories(Root))
        {
            string folder = dir.Replace('\\', '/');
            if (folder == AnimDir) continue;
            foreach (var f in Directory.GetFiles(folder, "*.fbx"))
            {
                if (!Path.GetFileName(f).ToLowerInvariant().Contains("rigged")) continue;
                try { Prepare(folder, f.Replace('\\', '/')); n++; }
                catch (System.Exception e) { Debug.LogWarning($"[Personnages] {f} : {e.Message}"); }
            }
        }
        PrepareAnimations();
        AssetDatabase.SaveAssets();
        Debug.Log($"[Personnages] {n} personnage(s) préparé(s).");
    }

    static void Prepare(string folder, string fbx)
    {
        string name = Path.GetFileName(folder);

        // 1) Rig humanoïde, pas d'animation dans le modèle
        var imp = (ModelImporter)AssetImporter.GetAtPath(fbx);
        imp.animationType = ModelImporterAnimationType.Human;
        imp.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
        imp.importAnimation = false;
        imp.importCameras = false;
        imp.importLights = false;
        imp.materialImportMode = ModelImporterMaterialImportMode.ImportViaMaterialDescription;
        imp.SaveAndReimport();

        // 2) Textures intégrées au FBX → Textures/
        string texDir = $"{folder}/Textures";
        if (!AssetDatabase.IsValidFolder(texDir)) AssetDatabase.CreateFolder(folder, "Textures");
        if (!Directory.GetFiles(texDir, "*.png").Any())
        {
            imp.ExtractTextures(texDir);
            AssetDatabase.Refresh();
        }
        string Find(string key) => Directory.GetFiles(texDir, "*.png")
            .Select(p => p.Replace('\\', '/'))
            .FirstOrDefault(p => Path.GetFileNameWithoutExtension(p).ToLowerInvariant().EndsWith(key));
        string baseCol = Find("basecolor") ?? Find("diffuse");
        string normal = Find("normal");
        string rough = Find("roughness");
        string metal = Find("metallic");

        // 3) Matériau URP
        string matDir = $"{folder}/Materials";
        if (!AssetDatabase.IsValidFolder(matDir)) AssetDatabase.CreateFolder(folder, "Materials");
        string matPath = $"{matDir}/{name}.mat";
        var shader = Shader.Find("Universal Render Pipeline/Lit");
        var mat = AssetDatabase.LoadAssetAtPath<Material>(matPath);
        if (mat == null) { mat = new Material(shader); AssetDatabase.CreateAsset(mat, matPath); }
        else mat.shader = shader;
        mat.SetColor("_BaseColor", Color.white);
        if (baseCol != null)
        {
            SetImport(baseCol, TextureImporterType.Default, true, false);
            mat.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>(baseCol));
        }
        if (normal != null)
        {
            SetImport(normal, TextureImporterType.NormalMap, false, false);
            mat.SetTexture("_BumpMap", AssetDatabase.LoadAssetAtPath<Texture2D>(normal));
            mat.SetFloat("_BumpScale", 1f);
            mat.EnableKeyword("_NORMALMAP");
        }
        var mask = BuildMask(rough, metal, $"{texDir}/{name}_mask.png");
        if (mask != null)
        {
            mat.SetTexture("_MetallicGlossMap", mask);
            mat.SetFloat("_Smoothness", 1f);
            mat.SetFloat("_SmoothnessTextureChannel", 0f);
            mat.EnableKeyword("_METALLICSPECGLOSSMAP");
        }
        else mat.SetFloat("_Smoothness", 0.25f);
        EditorUtility.SetDirty(mat);

        // 4) Tous les matériaux du FBX → notre matériau
        var go = AssetDatabase.LoadAssetAtPath<GameObject>(fbx);
        foreach (var m in go.GetComponentsInChildren<Renderer>(true).SelectMany(r => r.sharedMaterials).Where(m => m != null).Select(m => m.name).Distinct())
            imp.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), m), mat);
        imp.SaveAndReimport();

        // 5) Contrôle : avatar valide et taille
        var avatar = AssetDatabase.LoadAllAssetsAtPath(fbx).OfType<Avatar>().FirstOrDefault();
        go = AssetDatabase.LoadAssetAtPath<GameObject>(fbx);
        var rs = go.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        var tmp = (GameObject)Object.Instantiate(go);
        float h = MeasureHeight(tmp);
        Object.DestroyImmediate(tmp);
        Debug.Log($"[Personnages] {name} : avatar {(avatar != null && avatar.isValid && avatar.isHuman ? "humanoïde valide" : "INVALIDE")}, " +
                  $"hauteur {h:0.00} m, {rs.Sum(r => r.sharedMesh != null ? r.sharedMesh.triangles.Length / 3 : 0)} triangles, " +
                  $"textures : {(baseCol != null ? "couleur " : "")}{(normal != null ? "normal " : "")}{(mask != null ? "métal/brillance" : "")}");
    }

    /// Animations Mixamo : rig Humanoid, avatar créé depuis le fichier, boucle pour les déplacements et l'attente.
    static void PrepareAnimations()
    {
        if (!AssetDatabase.IsValidFolder(AnimDir)) return;
        foreach (var f in Directory.GetFiles(AnimDir, "*.fbx"))
        {
            string path = f.Replace('\\', '/');
            var imp = (ModelImporter)AssetImporter.GetAtPath(path);
            imp.animationType = ModelImporterAnimationType.Human;
            imp.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
            imp.importAnimation = true;
            imp.materialImportMode = ModelImporterMaterialImportMode.None;
            string low = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
            bool loop = !(low.Contains("looking around") || low.Contains("dying") || low.Contains("death") || low.Contains("scream") || low.Contains("attack") || low.Contains("pointing"));
            var clips = imp.defaultClipAnimations;
            foreach (var c in clips)
            {
                c.name = ClipName(path);
                c.loopTime = loop;
                c.lockRootRotation = true;
                c.lockRootHeightY = true;
                c.keepOriginalOrientation = true;
                c.keepOriginalPositionY = true;
                c.lockRootPositionXZ = true;   // le NavMeshAgent déplace le personnage
                c.keepOriginalPositionXZ = true;
            }
            imp.clipAnimations = clips;
            imp.SaveAndReimport();
        }
        BuildController();
    }

    /// "X Bot@Looking Around.fbx" → "Looking Around"
    static string ClipName(string path)
    {
        string n = Path.GetFileNameWithoutExtension(path);
        int at = n.IndexOf('@');
        return at >= 0 ? n.Substring(at + 1) : n;
    }

    static AnimationClip Clip(string name)
    {
        foreach (var f in Directory.GetFiles(AnimDir, "*.fbx"))
        {
            string path = f.Replace('\\', '/');
            if (ClipName(path) != name) continue;
            return AssetDatabase.LoadAllAssetsAtPath(path).OfType<AnimationClip>().FirstOrDefault(c => !c.name.StartsWith("__preview__"));
        }
        return null;
    }

    /// Contrôleur commun aux humains : attente / marche / course selon "Speed",
    /// et "Look" (déclencheur) pour regarder autour de soi à l'arrêt.
    static void BuildController()
    {
        var idle = Clip("Idle"); var walk = Clip("Walking"); var run = Clip("Running"); var look = Clip("Looking Around");
        if (idle == null || walk == null) { Debug.LogWarning("[Personnages] Il manque Idle ou Walking dans " + AnimDir); return; }

        AssetDatabase.DeleteAsset(ControllerPath);
        var ctrl = AnimatorController.CreateAnimatorControllerAtPath(ControllerPath);
        ctrl.AddParameter("Speed", AnimatorControllerParameterType.Float);
        ctrl.AddParameter("Look", AnimatorControllerParameterType.Trigger);
        ctrl.AddParameter("Greet", AnimatorControllerParameterType.Trigger);      // ReceptionistReaction
        ctrl.AddParameter("PlayerNear", AnimatorControllerParameterType.Bool);
        var sm = ctrl.layers[0].stateMachine;

        var loco = ctrl.CreateBlendTreeInController("Deplacement", out var tree, 0);
        tree.blendType = BlendTreeType.Simple1D;
        tree.blendParameter = "Speed";
        tree.useAutomaticThresholds = false;
        tree.AddChild(idle, 0f);
        tree.AddChild(walk, 1.4f);
        if (run != null) tree.AddChild(run, 4.5f);
        sm.defaultState = loco;

        if (look != null)
        {
            var ls = sm.AddState("Regarde autour");
            ls.motion = look;
            var tin = loco.AddTransition(ls);
            tin.hasExitTime = false; tin.duration = 0.3f;
            tin.AddCondition(AnimatorConditionMode.If, 0f, "Look");
            tin.AddCondition(AnimatorConditionMode.Less, 0.1f, "Speed");
            var back = ls.AddTransition(loco);
            back.hasExitTime = true; back.exitTime = 0.92f; back.duration = 0.3f;
            var move = ls.AddTransition(loco);
            move.hasExitTime = false; move.duration = 0.25f;
            move.AddCondition(AnimatorConditionMode.Greater, 0.3f, "Speed");
        }
        // Salut : "Waving" s'il a été téléchargé, sinon "Talking", joué une fois
        var greet = Clip("Waving") ?? Clip("Talking");
        if (greet != null)
        {
            var gs = sm.AddState("Salue");
            gs.motion = greet;
            var gin = loco.AddTransition(gs);
            gin.hasExitTime = false; gin.duration = 0.25f;
            gin.AddCondition(AnimatorConditionMode.If, 0f, "Greet");
            gin.AddCondition(AnimatorConditionMode.Less, 0.1f, "Speed");
            var gback = gs.AddTransition(loco);
            gback.hasExitTime = true; gback.exitTime = 0.9f; gback.duration = 0.35f;
        }

        // Regard vers le joueur (OnAnimatorIK) : passe IK sur le calque de base
        var layers = ctrl.layers;
        layers[0].iKPass = true;
        ctrl.layers = layers;

        EditorUtility.SetDirty(ctrl);
        Debug.Log($"[Personnages] Contrôleur {ControllerPath} : Idle, Walking{(run != null ? ", Running" : "")}{(look != null ? ", Looking Around" : "")}{(greet != null ? ", salut : " + greet.name : "")}.");
    }

    /// Hauteur réelle (sommet de la tête → pieds) d'une instance, en mètres.
    public static float MeasureHeight(GameObject inst)
    {
        float min = float.MaxValue, max = float.MinValue;
        var mesh = new Mesh();
        foreach (var smr in inst.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            smr.BakeMesh(mesh, false);
            foreach (var v in mesh.vertices)
            {
                float y = smr.transform.TransformPoint(v).y;
                if (y < min) min = y; if (y > max) max = y;
            }
        }
        Object.DestroyImmediate(mesh);
        return max > min ? max - min : 0f;
    }

    /// Le FBX riggé d'un dossier de personnage (null s'il n'existe pas encore).
    public static GameObject Model(string folder)
    {
        string dir = $"{Root}/{folder}";
        if (!Directory.Exists(dir)) return null;
        var f = Directory.GetFiles(dir, "*.fbx").FirstOrDefault(p => Path.GetFileName(p).ToLowerInvariant().Contains("rigged"));
        return f != null ? AssetDatabase.LoadAssetAtPath<GameObject>(f.Replace('\\', '/')) : null;
    }

    /// Place un personnage animé sous "parent" (pieds à l'origine, taille voulue).
    /// Renvoie null si le modèle ou le contrôleur manque.
    public static GameObject Spawn(string folder, Transform parent, int layer)
    {
        var model = Model(folder);
        var ctrl = AssetDatabase.LoadAssetAtPath<RuntimeAnimatorController>(ControllerPath);
        if (model == null || ctrl == null) return null;
        var go = (GameObject)PrefabUtility.InstantiatePrefab(model, parent);
        go.name = "Corps_" + folder;
        go.transform.localPosition = Vector3.zero;
        go.transform.localRotation = Quaternion.identity;
        float h = MeasureHeight(go);
        if (h > 0.1f && Heights.TryGetValue(folder, out var want)) go.transform.localScale = Vector3.one * (want / h);
        foreach (var t in go.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = layer;
        var anim = go.GetComponent<Animator>() ?? go.AddComponent<Animator>();
        anim.runtimeAnimatorController = ctrl;
        anim.applyRootMotion = false;
        anim.cullingMode = AnimatorCullingMode.CullUpdateTransforms;
        foreach (var smr in go.GetComponentsInChildren<SkinnedMeshRenderer>(true)) smr.updateWhenOffscreen = false;
        return go;
    }

    static Texture2D BuildMask(string rough, string metal, string maskPath)
    {
        Texture2D r = rough != null ? ReadLinear(rough) : null;
        Texture2D m = metal != null ? ReadLinear(metal) : null;
        var src = r ?? m;
        if (src == null) return null;
        int w = src.width, h = src.height;
        var rp = r?.GetPixels32();
        var mp = m != null && m.width == w && m.height == h ? m.GetPixels32() : null;
        var px = new Color32[w * h];
        for (int i = 0; i < px.Length; i++)
        {
            byte rv = rp != null ? rp[i].r : (byte)180;
            byte mv = mp != null ? mp[i].r : (byte)0;
            px[i] = new Color32(mv, 0, 0, (byte)(255 - rv));
        }
        var dst = new Texture2D(w, h, TextureFormat.RGBA32, false, true);
        dst.SetPixels32(px);
        File.WriteAllBytes(maskPath, dst.EncodeToPNG());
        Object.DestroyImmediate(dst);
        if (r != null) Object.DestroyImmediate(r);
        if (m != null) Object.DestroyImmediate(m);
        AssetDatabase.ImportAsset(maskPath);
        SetImport(maskPath, TextureImporterType.Default, false, false);
        return AssetDatabase.LoadAssetAtPath<Texture2D>(maskPath);
    }

    /// Copie lisible (valeurs linéaires, 8 bits) d'une texture du projet.
    static Texture2D ReadLinear(string path)
    {
        SetImport(path, TextureImporterType.Default, false, true);
        var t = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        if (t == null) return null;
        var copy = new Texture2D(t.width, t.height, TextureFormat.RGBA32, false, true);
        copy.SetPixels32(t.GetPixels32());
        copy.Apply();
        SetImport(path, TextureImporterType.Default, false, false);
        return copy;
    }

    static void SetImport(string path, TextureImporterType type, bool srgb, bool readable)
    {
        var ti = (TextureImporter)AssetImporter.GetAtPath(path);
        if (ti == null) return;
        bool dirty = ti.textureType != type || ti.sRGBTexture != srgb || ti.isReadable != readable
                     || ti.maxTextureSize != 2048 || ti.textureCompression != TextureImporterCompression.CompressedHQ;
        if (!dirty) return;
        ti.textureType = type;
        ti.sRGBTexture = srgb;
        ti.isReadable = readable;
        ti.maxTextureSize = 2048;
        ti.textureCompression = TextureImporterCompression.CompressedHQ;
        ti.SaveAndReimport();
    }
}
