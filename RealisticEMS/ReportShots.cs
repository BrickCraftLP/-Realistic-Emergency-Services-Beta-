using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace RealisticEMS
{
    /// <summary>
    /// Screenshots for the bug report: lists the game's Screenshots folder, makes small cached JPEG thumbnails the UI loads via
    /// coui://ems-shots/..., and shrinks a picked screenshot until it fits one Google Form field (base64 text, see LogExport).
    /// </summary>
    public static class ReportShots
    {
        public const int Max = 3, ListLimit = 24, ThumbWidth = 320;
        private const string Host = "ems-shots";
        private static bool s_Hosted;

        internal static string ShotsDir => Path.Combine(Application.persistentDataPath, "Screenshots");
        private static string ThumbDir => Path.Combine(Application.persistentDataPath, "ModsData", "RealisticEMS", "thumbs");
        private static string ThumbPath(string name) => Path.Combine(ThumbDir, name + ".jpg");

        /// <summary>Newest screenshots first, at most ListLimit.</summary>
        public static List<FileInfo> List()
        {
            var dir = new DirectoryInfo(ShotsDir);
            var files = new List<FileInfo>();
            if (!dir.Exists) return files;
            foreach (var f in dir.GetFiles())
            {
                string ext = f.Extension.ToLowerInvariant();
                if (ext == ".png" || ext == ".jpg" || ext == ".jpeg") files.Add(f);
            }
            files.Sort((a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));
            if (files.Count > ListLimit) files.RemoveRange(ListLimit, files.Count - ListLimit);
            return files;
        }

        public static bool HasThumb(string name) => File.Exists(ThumbPath(name));

        /// <summary>Makes one thumbnail. Decoding a 4K PNG takes ~0.2 s, so callers do one per frame.</summary>
        public static void MakeThumb(string name)
        {
            try
            {
                Directory.CreateDirectory(ThumbDir);
                if (!s_Hosted)
                {
                    Colossal.UI.UIManager.defaultUISystem.AddHostLocation(Host, ThumbDir, false, 0);
                    s_Hosted = true;
                }
                var src = Load(name);
                if (src == null) return;
                try { File.WriteAllBytes(ThumbPath(name), Encode(src, ThumbWidth, 70)); }
                finally { UnityEngine.Object.Destroy(src); }
            }
            catch (Exception e) { Log.Warn($"thumbnail failed for {name}: {e.Message}"); }
        }

        public static string ThumbUrl(string name) => "coui://" + Host + "/" + Uri.EscapeDataString(name) + ".jpg";

        /// <summary>Only plain file names of existing screenshots; the UI sends names, never paths.</summary>
        public static bool IsValid(string name) =>
            !string.IsNullOrEmpty(name) && Path.GetFileName(name) == name && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
            && File.Exists(Path.Combine(ShotsDir, name));

        /// <summary>"data:image/jpeg;base64,..." at most maxChars long: tries smaller sizes and lower quality until it fits.
        /// ponytail: one form field per screenshot caps it around 800 px wide; split over two fields if that is too small.</summary>
        public static string ToDataUrl(string name, int maxChars)
        {
            const string prefix = "data:image/jpeg;base64,";
            var src = Load(name);
            if (src == null) return null;
            try
            {
                int smallest = int.MaxValue;
                foreach (int w in new[] { 1280, 1024, 800, 640, 480, 360, 280, 200, 140 })
                    foreach (int q in new[] { 70, 50, 35, 20 })
                    {
                        string b64 = Convert.ToBase64String(Encode(src, Math.Min(w, src.width), q));
                        smallest = Math.Min(smallest, prefix.Length + b64.Length);
                        if (prefix.Length + b64.Length <= maxChars) return prefix + b64;
                    }
                Log.Warn($"screenshot too big even at 140 px: {name} {src.width}x{src.height}, smallest try {smallest} chars, limit {maxChars}");
                return null;
            }
            finally { UnityEngine.Object.Destroy(src); }
        }

        private static Texture2D Load(string name)
        {
            if (!IsValid(name)) return null;
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            if (tex.LoadImage(File.ReadAllBytes(Path.Combine(ShotsDir, name)))) return tex;
            UnityEngine.Object.Destroy(tex);
            return null;
        }

        /// <summary>GPU downscale (sRGB in, sRGB out, so colours stay right in the linear-space game) then JPEG.</summary>
        private static byte[] Encode(Texture2D src, int width, int quality)
        {
            int height = Math.Max(1, (int)Math.Round((double)src.height * width / src.width));
            var rt = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var prev = RenderTexture.active;
            var small = new Texture2D(width, height, TextureFormat.RGB24, false);
            try
            {
                Graphics.Blit(src, rt);
                RenderTexture.active = rt;
                small.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                small.Apply();
                return small.EncodeToJPG(quality);
            }
            finally
            {
                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(rt);
                UnityEngine.Object.Destroy(small);
            }
        }

        /// <summary>JSON for the UI: [{"name","url","time"}], url empty until the thumbnail exists.</summary>
        public static string ListJson(List<FileInfo> files)
        {
            var sb = new StringBuilder("[");
            for (int i = 0; i < files.Count; i++)
            {
                string n = files[i].Name;
                sb.Append(i == 0 ? "" : ",").Append("{\"name\":").Append(LogExport.Str(n))
                  .Append(",\"url\":").Append(LogExport.Str(HasThumb(n) ? ThumbUrl(n) : ""))
                  .Append(",\"time\":").Append(LogExport.Str(files[i].LastWriteTime.ToString("dd.MM. HH:mm"))).Append('}');
            }
            return sb.Append(']').ToString();
        }
    }
}
