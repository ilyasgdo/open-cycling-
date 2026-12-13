using System;
using System.IO;
using UnityEngine;
using Velo.Core.Data.Routes;

namespace Velo.Procedural.Services
{
    /// <summary>
    /// Local disk cache for Map-to-3D RoutePackages keyed by route hash.
    /// Avoids redundant DEM/Overpass API calls and guarantees &lt; 3 s offline reloads.
    /// </summary>
    public sealed class RoutePackageCache
    {
        private readonly string _cacheDirectory;

        public RoutePackageCache(string cacheDirectory)
        {
            _cacheDirectory = cacheDirectory;
            if (!Directory.Exists(_cacheDirectory))
            {
                Directory.CreateDirectory(_cacheDirectory);
            }
        }

        public string GetPathForHash(string routeHash)
        {
            return Path.Combine(_cacheDirectory, $"route_{routeHash}.json");
        }

        public bool TryLoad(string routeHash, out RoutePackage package)
        {
            package = null;
            if (string.IsNullOrEmpty(routeHash)) return false;

            string path = GetPathForHash(routeHash);
            if (!File.Exists(path)) return false;

            try
            {
                string json = File.ReadAllText(path);
                package = JsonUtility.FromJson<RoutePackage>(json);
                return package != null && package.TrackPoints != null && package.TrackPoints.Count >= 2;
            }
            catch (Exception)
            {
                package = null;
                return false;
            }
        }

        public void Save(RoutePackage package)
        {
            if (package == null || package.Summary == null || string.IsNullOrEmpty(package.Summary.RouteHash))
            {
                return;
            }

            string path = GetPathForHash(package.Summary.RouteHash);
            string json = JsonUtility.ToJson(package, prettyPrint: false);
            File.WriteAllText(path, json);
        }
    }
}
