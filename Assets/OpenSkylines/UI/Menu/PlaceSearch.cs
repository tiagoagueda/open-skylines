using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.Networking;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.UI
{
    /// <summary>
    /// Finds places by name with a Nominatim server (OpenStreetMap's own by
    /// default). Searches only when the player presses Enter or the button:
    /// the public server allows one request a second and no search-as-you-type.
    /// </summary>
    public static class PlaceSearch
    {
        public sealed class Result
        {
            public string Name;
            public double Latitude;
            public double Longitude;

            /// <summary>South, north, west, east in degrees, or null.</summary>
            public double[] Bounds;
        }

        [Serializable]
        class Item
        {
            public string display_name;
            public string lat;
            public string lon;
            public string[] boundingbox;
        }

        [Serializable]
        class Wrapper
        {
            public Item[] items;
        }

        static float s_LastRequest = -10f;

        public static void Search(string query, Action<List<Result>, string> done)
        {
            if (string.IsNullOrWhiteSpace(query))
            {
                done(new List<Result>(), null);
                return;
            }

            if (Time.realtimeSinceStartup - s_LastRequest < 1.1f)
            {
                done(null, Translations.Mark("Wait a second between searches."));
                return;
            }

            s_LastRequest = Time.realtimeSinceStartup;
            string url = UserSettings.Current.SearchServer + "?format=json&limit=6&q=" + UnityWebRequest.EscapeURL(query.Trim());
            UnityWebRequest request = UnityWebRequest.Get(url);
            request.SetRequestHeader("User-Agent", PlacePicker.UserAgent);
            request.timeout = 20;
            request.SendWebRequest().completed += _ =>
            {
                try
                {
                    if (request.result != UnityWebRequest.Result.Success)
                    {
                        done(null, request.error);
                        return;
                    }

                    List<Result> results;
                    try
                    {
                        results = Parse(request.downloadHandler.text);
                    }
                    catch (Exception)
                    {
                        // JsonUtility throws on anything that is not JSON (a proxy's error page, a cut-off answer);
                        // without this, done is never called and "Searching..." stays up.
                        done(null, Translations.Mark("The search server's answer could not be read."));
                        return;
                    }

                    done(results, null);
                }
                finally
                {
                    request.Dispose();
                }
            };
        }

        /// <summary>Reads Nominatim's JSON array of places.</summary>
        public static List<Result> Parse(string json)
        {
            var results = new List<Result>();
            Wrapper wrapper = JsonUtility.FromJson<Wrapper>("{\"items\":" + json + "}");
            if (wrapper?.items == null)
            {
                return results;
            }

            foreach (Item item in wrapper.items)
            {
                if (!double.TryParse(item.lat, NumberStyles.Float, CultureInfo.InvariantCulture, out double lat) ||
                    !double.TryParse(item.lon, NumberStyles.Float, CultureInfo.InvariantCulture, out double lon))
                {
                    continue;
                }

                double[] bounds = null;
                if (item.boundingbox != null && item.boundingbox.Length == 4)
                {
                    bounds = new double[4];
                    for (int i = 0; i < 4; i++)
                    {
                        double.TryParse(item.boundingbox[i], NumberStyles.Float, CultureInfo.InvariantCulture, out bounds[i]);
                    }
                }

                results.Add(new Result { Name = item.display_name, Latitude = lat, Longitude = lon, Bounds = bounds });
            }

            return results;
        }
    }
}
