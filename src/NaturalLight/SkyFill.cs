using System;
using System.Collections.Generic;
using Keystone;
using UnityEngine;
using UnityEngine.Rendering;

namespace NaturalLight
{
    /// <summary>
    /// The light from all round beside the Deferred mod (LGhassen's, which draws the game's scene in the order newer engines do).
    ///
    /// What this mod works out of the sky's, the clouds' and the ground's light goes to the game as nine numbers a colour, and the game's
    /// own shaders take them from there. Deferred draws the craft and the land with shaders of its own, which leave them out: its light
    /// from all round is the game's small picture of the surroundings, blurred. That picture knows nothing of the weather's clouds. Seen
    /// on 2026-12-28, in rain at the launch pad: a white rocket nearly black before a bright grey sky, where without Deferred it is white.
    ///
    /// So while this mod lights the scene, Deferred's share is taken out for the time its mirrors are drawn (its own number for how bright
    /// it is goes to nothing, and comes back after), and in its place each pixel is given what the game's own shaders would have given
    /// it (tools/shaderpack/skyfill.glsl). Its reflections, its lamps and its settings stay as they are, and with this mod's light turned
    /// off all of it is Deferred's again. It costs one look at each pixel.
    /// </summary>
    static class SkyFill
    {
        const string Theirs = "Deferred/";              // (how the shaders it puts in the engine's place are named)
        static readonly int idBright = Shader.PropertyToID("deferredAmbientBrightness"), idLegacy = Shader.PropertyToID("legacyAmbientColor");
        static readonly int idSheet = Shader.PropertyToID("_FillSheet"), idLast = Shader.PropertyToID("_FillLast");
        static readonly int[] idOne = { Shader.PropertyToID("_FillRed"), Shader.PropertyToID("_FillGreen"), Shader.PropertyToID("_FillBlue") };
        static readonly int[] idTwo = { Shader.PropertyToID("_FillRed2"), Shader.PropertyToID("_FillGreen2"), Shader.PropertyToID("_FillBlue2") };

        sealed class Held { public CommandBuffer Before, After; public Material Made; public bool Bright, On; }
        static readonly Dictionary<Camera, Held> held = new Dictionary<Camera, Held>();
        static readonly List<Camera> gone = new List<Camera>();
        static Shader added, multiplied;
        static bool looked;
        static Mesh sheet;
        static float theirs;

        /// <summary>What it is doing, for the mod's page and the log.</summary>
        public static string Report { get; private set; } = "";

#if DEV
        /// <summary>(For the development build: "off" leaves the light from all round to Deferred, to compare; "on" is as released.)</summary>
        public static bool Off;
        /// <summary>(For the development build: the game's small picture of the surroundings, its six sides side by side in a file, and each side's mean light.)</summary>
        public static string Around(string path)
        {
            ReflectionProbe p = FlightCamera.fetch != null && FlightCamera.fetch.reflectionProbe != null ? FlightCamera.fetch.reflectionProbe.probeComponent : null;
            if (p == null) return "no picture of the surroundings";
            if (path == "on" || path == "off") { FlightCamera.fetch.reflectionProbe.Enable(path == "on"); return "asked for " + path + "; the game's setting " + GameSettings.REFLECTION_PROBE_REFRESH_MODE + ", size " + GameSettings.REFLECTION_PROBE_TEXTURE_RESOLUTION; }
            var o = new System.Text.StringBuilder(p.name + ": " + p.mode + ", " + p.refreshMode + ", " + p.resolution + " wide, hdr " + p.hdr + ", strength " + p.intensity + ", sees layers " + p.cullingMask + ", clears by " + p.clearFlags + " " + p.backgroundColor + ", from " + p.nearClipPlane + " to " + p.farClipPlane + " m, on " + p.isActiveAndEnabled);
            var made = p.texture as RenderTexture;
            if (made == null) return o + "; texture " + (p.texture != null ? p.texture.GetType().Name + " " + p.texture.name : "none");
            string[] side = { "+x", "-x", "+y", "-y", "+z", "-z" };
            var all = new Texture2D(6 * made.width, made.height, TextureFormat.RGBAHalf, false, true); RenderTexture was = RenderTexture.active;
            for (int f = 0; f < 6; f++)
            {
                Graphics.SetRenderTarget(made, 0, (CubemapFace)f); var one = new Texture2D(made.width, made.height, TextureFormat.RGBAHalf, false, true); one.ReadPixels(new Rect(0, 0, made.width, made.height), 0, 0); one.Apply();
                Color[] c = one.GetPixels(); Color sum = Color.clear; float most = 0f; foreach (Color q in c) { sum += q; most = Mathf.Max(most, q.maxColorComponent); }
                o.Append("; ").Append(side[f]).Append(" ").Append((sum / c.Length).ToString("F3")).Append(" most ").Append(most.ToString("F2")); all.SetPixels(f * made.width, 0, made.width, made.height, c); UnityEngine.Object.Destroy(one);
            }
            RenderTexture.active = was; all.Apply(); if (path.Length > 0) System.IO.File.WriteAllBytes(path, all.EncodeToPNG()); UnityEngine.Object.Destroy(all);
            return o + "; the game's plain light " + RenderSettings.ambientLight + ", Deferred's number " + Shader.GetGlobalFloat(idBright);
        }
        static string instead = "sky", seen = "";
        // (what the engine's own word for HDR says once a camera has culled, is about to draw, and has drawn)
        static readonly Dictionary<string, string> word = new Dictionary<string, string>();
        static bool listens;
        static void Say(Camera c, string when) { if (c.name.StartsWith("Camera 0")) word[c.name + " " + when] = (Shader.IsKeywordEnabled("UNITY_HDR_ON") ? "HDR" : "no HDR") + ", allowed " + c.allowHDR + ", into " + (c.targetTexture != null ? c.targetTexture.name + " " + c.targetTexture.format : "the screen") + (c.forceIntoRenderTexture ? " by a picture" : "") + ", path " + c.actualRenderingPath; }
        static void Listen() { if (listens) return; listens = true; Camera.onPreCull += c => Say(c, "culls"); Camera.onPreRender += c => Say(c, "draws"); Camera.onPostRender += c => Say(c, "drew"); }
        static int looks;
        static float lookX, lookY;
        // (what is being drawn into at each of the engine's moments, one moment a frame)
        static readonly CameraEvent[] moments = { CameraEvent.BeforeGBuffer, CameraEvent.AfterGBuffer, CameraEvent.BeforeReflections, CameraEvent.AfterReflections, CameraEvent.BeforeLighting, CameraEvent.AfterLighting, CameraEvent.BeforeFinalPass, CameraEvent.AfterFinalPass, CameraEvent.BeforeForwardOpaque, CameraEvent.BeforeImageEffectsOpaque, CameraEvent.AfterEverything };
        static int momentAt = 99; static CommandBuffer momentBuffer; static BuiltinRenderTextureType momentOf = BuiltinRenderTextureType.CurrentActive;
        static void Moments(Camera cam)
        {
            if (cam.name != "Camera 00") return;
            if (momentBuffer != null) { foreach (CameraEvent e in moments) cam.RemoveCommandBuffer(e, momentBuffer); momentBuffer.Release(); momentBuffer = null; }
            if (momentAt >= 2 * moments.Length) return;
            // (each moment twice: a frame let go by between)
            if (momentAt % 2 == 0)
            {
                CameraEvent e = moments[momentAt / 2]; momentBuffer = new CommandBuffer { name = "a look" };
                var kept = new RenderTexture(cam.pixelWidth, cam.pixelHeight, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear); kept.Create(); momentBuffer.Blit(momentOf, kept);
                momentBuffer.RequestAsyncReadback(kept, r => { var all = r.GetData<Vector4>(); Vector4 v = all[(int)(lookY * (kept.height - 1)) * kept.width + (int)(lookX * (kept.width - 1))], w = all[(int)(0.95f * (kept.height - 1)) * kept.width + 20]; seen += "; " + e + " " + v.ToString("F4") + " sky " + w.ToString("F3"); kept.Release(); });
                cam.AddCommandBuffer(e, momentBuffer);
            }
            momentAt++;
        }
        static void Look(CommandBuffer into, Camera cam, string when)
        {
            var kept = new RenderTexture(cam.pixelWidth, cam.pixelHeight, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear); kept.Create();
            into.Blit(Shader.IsKeywordEnabled("UNITY_HDR_ON") ? BuiltinRenderTextureType.CurrentActive : BuiltinRenderTextureType.GBuffer3, kept);
            into.RequestAsyncReadback(kept, r => { Vector4 v = r.GetData<Vector4>()[(int)(lookY * (kept.height - 1)) * kept.width + (int)(lookX * (kept.width - 1))]; seen += "; " + cam.name + " " + when + (Shader.IsKeywordEnabled("UNITY_HDR_ON") ? " (HDR) " : " (no HDR) ") + v.ToString("F4"); kept.Release(); });
        }
        /// <summary>(For the development build: what is drawn whose object's name holds a word, within a kilometre of the camera: its shader, its place in the order, its passes.)</summary>
        public static string Drawn(string word)
        {
            var o = new System.Text.StringBuilder(); int n = 0; Vector3 eye = FlightCamera.fetch.cameras[0].transform.position;
            foreach (Renderer r in UnityEngine.Object.FindObjectsOfType<Renderer>())
            {
                if (r.sharedMaterial == null || (r.bounds.center - eye).magnitude > 1000f || (r.name + " " + r.sharedMaterial.name + " " + r.sharedMaterial.shader.name + " " + (r.transform.parent != null ? r.transform.parent.name : "")).IndexOf(word, StringComparison.OrdinalIgnoreCase) < 0 || ++n > 12) continue;
                Material m = r.sharedMaterial; o.Append(r.GetType().Name).Append(" ").Append(r.name).Append(" (").Append(r.transform.parent != null ? r.transform.parent.name : "").Append("), layer ").Append(r.gameObject.layer).Append(", ").Append((r.bounds.center - eye).magnitude.ToString("F0")).Append(" m: ").Append(m.shader.name).Append(", order ").Append(m.renderQueue).Append(", words ").Append(string.Join(" ", m.shaderKeywords)).Append(", passes");
                for (int i = 0; i < m.passCount; i++) o.Append(" ").Append(m.GetPassName(i)).Append("/").Append(m.shader.FindPassTagValue(i, new ShaderTagId("LightMode")).name);
                foreach (string c in new[] { "_Color", "_EmissiveColor", "_SpecColor" }) if (m.HasProperty(c)) o.Append(", ").Append(c).Append(" ").Append(m.GetColor(c));
                o.Append("\n");
            }
            return n + " found; the plain light " + RenderSettings.ambientLight + ", " + RenderSettings.ambientMode + ", " + Shader.GetGlobalColor(idLegacy) + "\n" + o;
        }
        public static string Trial(string arg)
        {
            // ("dim", "bright": the scene's cameras without HDR, or with it)
            if (arg == "dim" || arg == "bright") foreach (Camera c in Camera.allCameras) c.allowHDR = arg == "bright";
            // ("plain", "dressed": without whatever else works on the finished picture, or with it)
            else if (arg == "plain" || arg == "dressed")
            {
                string off = ""; foreach (Camera c in FlightCamera.fetch.cameras) foreach (Behaviour b in c.GetComponents<Behaviour>())
                {
                    if (b == null || b is Camera || b.GetType().Assembly == typeof(Camera).Assembly) continue;
                    bool works = b.GetType().GetMethod("OnRenderImage", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic) != null || b.GetType().Name.Contains("PostProcess");
                    if (works) { b.enabled = arg == "dressed"; off += " " + b.GetType().Name; }
                }
                return arg + ":" + off;
            }
            // ("flat", "none", "sky": an even grey light instead of the sky's, none at all, or the sky's; "look x y": what the light's own picture holds there, x and y from 0 to 1, in the next frame, before and after)
            else if (arg == "word") { Listen(); string o = ""; foreach (var k in word) o += k.Key + ": " + k.Value + "; "; return o; }
            else if (arg == "flat" || arg == "none" || arg == "sky") { instead = arg; return "the light from all round: " + arg; }
            else if (arg.StartsWith("moments")) { string[] w = arg.Split(' '); lookX = float.Parse(w[1], System.Globalization.CultureInfo.InvariantCulture); lookY = float.Parse(w[2], System.Globalization.CultureInfo.InvariantCulture); momentOf = w.Length > 3 ? (BuiltinRenderTextureType)Enum.Parse(typeof(BuiltinRenderTextureType), w[3]) : BuiltinRenderTextureType.CurrentActive; momentAt = 0; string had = seen; seen = ""; return had; }
            else if (arg.StartsWith("look")) { string[] w = arg.Split(' '); lookX = float.Parse(w[1], System.Globalization.CultureInfo.InvariantCulture); lookY = float.Parse(w[2], System.Globalization.CultureInfo.InvariantCulture); looks = 2; string had = seen; seen = ""; return had; }
            else Off = arg == "off";
            string all = ""; foreach (Camera c in FlightCamera.fetch.cameras) all += "; " + c.name + (c.allowHDR ? " with HDR" : " without HDR");
            return "the light from all round beside Deferred: " + (Off ? "Deferred's own" : "ours") + "; " + Report + all;
        }
#endif

        /// <summary>Whether this camera's light from all round is Deferred's: drawn in that order, with the shader Deferred puts in the engine's place for mirrors, which is where it adds it.</summary>
        static bool Asked(Camera cam)
        {
            if (cam.actualRenderingPath != RenderingPath.DeferredShading) return false;
            if (GraphicsSettings.GetShaderMode(BuiltinShaderType.DeferredReflections) != BuiltinShaderMode.UseCustom) return false;
            Shader its = GraphicsSettings.GetCustomShader(BuiltinShaderType.DeferredReflections);
            return its != null && its.name.StartsWith(Theirs, StringComparison.Ordinal);
        }

        /// <summary>As a camera of the scene, or of a cockpit's inside, is about to draw: the light from all round it is to have.</summary>
        public static void Give(Camera cam, SphericalHarmonicsL2 round)
        {
#if DEV
            Moments(cam);
#endif
            held.TryGetValue(cam, out Held h);
            bool wanted = Asked(cam);
#if DEV
            wanted &= !Off;
#endif
            if (!wanted) { if (h != null) Take(cam, h); return; }
            if (!looked)
            {
                looked = true;
                added = OwnShader.Load("skyfill.bundle", "NaturalLight/SkyFill", "the light from the sky beside Deferred", out string why);
                multiplied = OwnShader.Load("skyfilllog.bundle", "NaturalLight/SkyFillLog", "the light from the sky beside Deferred", out string whyToo);
                Report = added != null && multiplied != null ? "beside Deferred, the light from all round is this mod's" : "beside Deferred, the light from all round is Deferred's own: " + (added == null ? why : whyToo);
                Kit.Log("Natural Light", Report + ".");
            }
            if (added == null || multiplied == null) return;
            // (whether the engine gathers this camera's light with HDR, by its own word: not by what the camera allows, for cameras that draw one picture together all have it as soon as one of them does)
            bool bright = Shader.IsKeywordEnabled("UNITY_HDR_ON");
            if (h == null || h.Made == null || h.Bright != bright)
            {
                if (h != null) Take(cam, h);
                if (sheet == null) sheet = OwnShader.Sheet();
                h = new Held { Before = new CommandBuffer { name = "Natural Light, Deferred's light from all round out" }, After = new CommandBuffer { name = "Natural Light, light from all round" },
                    Made = new Material(bright ? added : multiplied) { hideFlags = HideFlags.HideAndDontSave }, Bright = bright };
                h.Made.SetVector(idSheet, new Vector4(1f, 1f, 0.5f, 1f));
                h.Before.SetGlobalFloat(idBright, 0f); h.Before.SetGlobalColor(idLegacy, Color.clear);
                held[cam] = h;
            }
            // (the nine numbers a colour, put together as the engine hands them to the game's own shaders)
            for (int c = 0; c < 3; c++)
            {
                h.Made.SetVector(idOne[c], new Vector4(round[c, 3], round[c, 1], round[c, 2], round[c, 0] - round[c, 6]));
                h.Made.SetVector(idTwo[c], new Vector4(round[c, 4], round[c, 5], 3f * round[c, 6], round[c, 7]));
            }
            h.Made.SetVector(idLast, new Vector4(round[0, 8], round[1, 8], round[2, 8], h.Bright ? 0f : 1f));
            // (its own number, as it has it now, put back once its mirrors are drawn. Read while it is not ours: nought is never kept)
            float now = Shader.GetGlobalFloat(idBright);
            if (now > 0f) theirs = now;
            h.After.Clear();
            h.After.SetGlobalFloat(idBright, theirs); h.After.SetGlobalColor(idLegacy, RenderSettings.ambientLight);
            // (with HDR the light is gathered in the camera's own picture; without, in one of its own, as powers of a half. Just then neither is drawn into, but the mirrors' own small picture, which comes on top of it after.
            // Ours goes where the light is, and by the more of the two, not on top: things drawn by shaders Deferred does not replace have this same light from the engine already. The flags at the launch site,
            // cloth with a shader of its own, shone white in the rain with twice as much: 2026-12-28)
            h.After.SetRenderTarget(h.Bright ? BuiltinRenderTextureType.CameraTarget : BuiltinRenderTextureType.GBuffer3);
#if DEV
            if (instead == "flat") { var even = new SphericalHarmonicsL2(); even.AddAmbientLight(new Color(0.5f, 0.5f, 0.5f)); for (int c = 0; c < 3; c++) { h.Made.SetVector(idOne[c], new Vector4(even[c, 3], even[c, 1], even[c, 2], even[c, 0] - even[c, 6])); h.Made.SetVector(idTwo[c], Vector4.zero); } h.Made.SetVector(idLast, new Vector4(0f, 0f, 0f, h.Bright ? 0f : 1f)); }
            if (looks == 1) Look(h.After, cam, "before");
            if (instead != "none")
#endif
            h.After.DrawMesh(sheet, Matrix4x4.identity, h.Made, 0, 0);
#if DEV
            if (looks == 2) Look(h.After, cam, "after");
            if (looks > 0 && cam.name == "Camera 00") looks--;
#endif
            if (!h.On)
            {
                cam.AddCommandBuffer(CameraEvent.BeforeReflections, h.Before);
                cam.AddCommandBuffer(CameraEvent.AfterReflections, h.After);
                h.On = true;
            }
            // (and with the light from all round right, a weather mod can dim the sun here as well)
            Keystone.Weather.KeepRoundLit();
        }

        static void Take(Camera cam, Held h)
        {
            if (cam != null && h.On) { cam.RemoveCommandBuffer(CameraEvent.BeforeReflections, h.Before); cam.RemoveCommandBuffer(CameraEvent.AfterReflections, h.After); }
            h.On = false;
            h.Before?.Release(); h.After?.Release();
            if (h.Made != null) UnityEngine.Object.Destroy(h.Made);
            held.Remove(cam);
        }

        /// <summary>A camera that is to have the game's own light again.</summary>
        public static void Leave(Camera cam) { if (held.Count > 0 && held.TryGetValue(cam, out Held h)) Take(cam, h); }

        /// <summary>All of them, when the scene ends or this mod's light is turned off.</summary>
        public static void LeaveAll()
        {
            if (held.Count == 0) return;
            gone.Clear(); gone.AddRange(held.Keys);
            foreach (Camera cam in gone) Take(cam, held[cam]);
            held.Clear();
        }
    }
}
