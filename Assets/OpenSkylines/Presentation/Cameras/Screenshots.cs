using System;
using System.Collections;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;

namespace OpenSkylines.Presentation.Cameras
{
    /// <summary>
    /// Screenshots of the city: F12 takes one without the interface, Shift+F12 with
    /// it. Files go to <c>&lt;persistent data&gt;/Screenshots</c> as PNG. Photo mode
    /// sets <see cref="SuperSize"/> to shoot at two or four times the screen size.
    /// </summary>
    public sealed class Screenshots : MonoBehaviour
    {
        static Screenshots s_Instance;
        static bool s_Busy;

        /// <summary>Raised with true just before a shot without the interface, and false right after: hide and show the UI.</summary>
        public static event Action<bool> HideInterface;

        /// <summary>Raised with the file path once a screenshot is written.</summary>
        public static event Action<string> Saved;

        /// <summary>Multiple of the screen size to shoot at (1, 2 or 4).</summary>
        public static int SuperSize { get; set; } = 1;

        public static string Folder => Path.Combine(Application.persistentDataPath, "Screenshots");

        public static bool Busy => s_Busy;

        /// <summary>Takes a screenshot at the end of the frame. Returns false when one is already being taken or nothing can shoot.</summary>
        public static bool Take(bool withInterface = false, string path = null)
        {
            if (s_Busy)
            {
                return false;
            }

            if (s_Instance == null)
            {
                var host = new GameObject("Screenshots") { hideFlags = HideFlags.HideAndDontSave };
                DontDestroyOnLoad(host);
                s_Instance = host.AddComponent<Screenshots>();
            }

            s_Busy = true;
            s_Instance.StartCoroutine(s_Instance.Shoot(withInterface, path));
            return true;
        }

        /// <summary>A new file name in the screenshot folder: the city and the time.</summary>
        public static string NextPath()
        {
            string city = Core.Setup.GameSetup.Current.CityNameOr(Core.Terrain.MapSession.Name) ?? "OpenSkylines";
            foreach (char c in Path.GetInvalidFileNameChars())
            {
                city = city.Replace(c, '_');
            }

            string stamp = DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss", System.Globalization.CultureInfo.InvariantCulture);
            string path = Path.Combine(Folder, $"{city} {stamp}.png");
            for (int i = 2; File.Exists(path); i++)
            {
                path = Path.Combine(Folder, $"{city} {stamp} ({i}).png");
            }

            return path;
        }

        IEnumerator Shoot(bool withInterface, string path)
        {
            try
            {
                if (!withInterface)
                {
                    HideInterface?.Invoke(true);

                    // One whole frame without the panels, then capture at its end.
                    yield return null;
                }

                yield return new WaitForEndOfFrame();
                Texture2D texture = Capture(withInterface ? 1 : Mathf.Clamp(SuperSize, 1, 4));
                if (!withInterface)
                {
                    HideInterface?.Invoke(false);
                }

                byte[] png = texture.EncodeToPNG();
                Destroy(texture);
                path ??= NextPath();
                Task write = Task.Run(() =>
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
                    File.WriteAllBytes(path, png);
                });
                while (!write.IsCompleted)
                {
                    yield return null;
                }

                if (write.IsFaulted)
                {
                    Debug.LogWarning($"OpenSkylines: could not save the screenshot: {write.Exception?.GetBaseException().Message}");
                }
                else
                {
                    Debug.Log($"OpenSkylines: screenshot saved to {path}");
                    Saved?.Invoke(path);
                }
            }
            finally
            {
                s_Busy = false;
            }
        }

        /// <summary>
        /// Reads the finished frame (size 1), or renders the city camera again into a bigger
        /// target (2 or 4 times the screen, at most the largest texture the GPU takes).
        /// Bigger shots have no interface, since the panels are drawn on the screen only.
        /// </summary>
        static Texture2D Capture(int superSize)
        {
            int width = Screen.width, height = Screen.height;
            var controller = FindAnyObjectByType<RtsCameraController>();
            Camera camera = controller != null ? controller.Camera : Camera.main;
            if (superSize > 1 && camera != null)
            {
                int max = SystemInfo.maxTextureSize;
                while (superSize > 1 && (width * superSize > max || height * superSize > max))
                {
                    superSize /= 2;
                }

                width *= superSize;
                height *= superSize;
                RenderTexture target = RenderTexture.GetTemporary(width, height, 24, RenderTextureFormat.ARGB32);
                RenderTexture previousTarget = camera.targetTexture;
                camera.targetTexture = target;
                camera.Render();
                camera.targetTexture = previousTarget;
                RenderTexture previousActive = RenderTexture.active;
                RenderTexture.active = target;
                Texture2D big = ReadActive(width, height);
                RenderTexture.active = previousActive;
                RenderTexture.ReleaseTemporary(target);
                return big;
            }

            return ReadActive(width, height);
        }

        /// <summary>
        /// A small JPEG of what the city camera sees now, without the
        /// interface, at most <paramref name="maxBytes"/>: a save's picture.
        /// Null when there is no camera or no graphics, or it cannot be made.
        /// </summary>
        public static byte[] CityThumbnail(int width, int height, int maxBytes)
        {
            var controller = FindAnyObjectByType<RtsCameraController>();
            Camera camera = controller != null ? controller.Camera : Camera.main;
            if (camera == null || SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
            {
                return null;
            }

            RenderTexture target = RenderTexture.GetTemporary(width, height, 24, RenderTextureFormat.ARGB32);
            RenderTexture previousTarget = camera.targetTexture;
            RenderTexture previousActive = RenderTexture.active;
            Texture2D picture = null;
            try
            {
                camera.targetTexture = target;
                camera.Render();
                RenderTexture.active = target;
                picture = ReadActive(width, height);
                for (int quality = 75; quality >= 35; quality -= 20)
                {
                    byte[] jpeg = picture.EncodeToJPG(quality);
                    if (jpeg.Length <= maxBytes)
                    {
                        return jpeg;
                    }
                }

                return null;
            }
            catch (Exception e)
            {
                // A save goes on without its picture.
                Debug.LogWarning($"OpenSkylines: no picture for the save ({e.Message})");
                return null;
            }
            finally
            {
                camera.targetTexture = previousTarget;
                RenderTexture.active = previousActive;
                RenderTexture.ReleaseTemporary(target);
                if (picture != null)
                {
                    if (Application.isPlaying) Destroy(picture);
                    else DestroyImmediate(picture);
                }
            }
        }

        static Texture2D ReadActive(int width, int height)
        {
            var texture = new Texture2D(width, height, TextureFormat.RGB24, false);
            texture.ReadPixels(new Rect(0, 0, width, height), 0, 0);
            texture.Apply();
            return texture;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Instance = null;
            s_Busy = false;
            HideInterface = null;
            Saved = null;
            SuperSize = 1;
        }
    }
}
