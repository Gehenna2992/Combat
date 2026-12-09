using System;
using System.IO;
using UnityEngine;

namespace CombatEditor.Authoring
{
    /// <summary>Owns a temporary texture loaded from a local manual PNG.</summary>
    public sealed class CombatManualImageAsset : IDisposable
    {
        public Texture2D Texture { get; private set; }
        public string AbsolutePath { get; private set; }
        public string Error { get; private set; }

        public static CombatManualImageAsset Load(string documentationDirectory, string reference)
        {
            var result = new CombatManualImageAsset();
            try
            {
                if (string.IsNullOrWhiteSpace(documentationDirectory))
                    return result.Fail("无法确定图片所在的手册目录。");
                if (string.IsNullOrWhiteSpace(reference) || Path.IsPathRooted(reference) || Uri.TryCreate(reference, UriKind.Absolute, out _))
                    return result.Fail("图片必须使用手册目录内的相对路径；不读取网络图片。");
                string root = Path.GetFullPath(documentationDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                string path = Path.GetFullPath(Path.Combine(root, reference.Replace('/', Path.DirectorySeparatorChar)));
                if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    return result.Fail("图片路径超出了手册目录。");
                return LoadFile(path);
            }
            catch (ArgumentException) { return result.Fail("图片路径无效。"); }
            catch (NotSupportedException) { return result.Fail("图片路径无效。"); }
            catch (IOException ex) { return result.Fail("无法读取图片：" + ex.Message); }
        }

        public static CombatManualImageAsset LoadFile(string path)
        {
            var result = new CombatManualImageAsset();
            try
            {
                if (string.IsNullOrEmpty(path) || path.StartsWith(@"\\", StringComparison.Ordinal) ||
                    path.StartsWith("//", StringComparison.Ordinal) || !Path.IsPathRooted(path) ||
                    !string.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase))
                    return result.Fail("仅支持本地 PNG 图片。");
                result.AbsolutePath = Path.GetFullPath(path);
                if (!File.Exists(result.AbsolutePath)) return result.Fail("找不到图片文件，请确认手册的 Images 目录已完整导入。");
                byte[] bytes = File.ReadAllBytes(result.AbsolutePath);
                byte[] signature = { 137, 80, 78, 71, 13, 10, 26, 10 };
                if (bytes.Length < signature.Length) return result.Fail("图片不是有效的 PNG 文件。");
                for (int i = 0; i < signature.Length; i++)
                    if (bytes[i] != signature[i]) return result.Fail("图片不是有效的 PNG 文件。");
                result.Texture = new Texture2D(2, 2, TextureFormat.RGBA32, false)
                { name = "手册图片 · " + Path.GetFileName(path), hideFlags = HideFlags.HideAndDontSave };
                if (!ImageConversion.LoadImage(result.Texture, bytes, true)) return result.Fail("PNG 图片解码失败。");
                return result;
            }
            catch (ArgumentException) { return result.Fail("图片路径无效。"); }
            catch (NotSupportedException) { return result.Fail("图片路径无效。"); }
            catch (IOException ex) { return result.Fail("无法读取图片：" + ex.Message); }
            catch (UnauthorizedAccessException) { return result.Fail("没有读取图片文件的权限。"); }
            catch (UnityException ex) { return result.Fail("无法显示 PNG 图片：" + ex.Message); }
        }

        CombatManualImageAsset Fail(string message)
        {
            Dispose(); Error = message; return this;
        }

        public void Dispose()
        {
            if (Texture) UnityEngine.Object.DestroyImmediate(Texture);
            Texture = null;
        }
    }
}
