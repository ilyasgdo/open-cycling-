using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using UnityEngine;
using Velo.Core.Data.Routes;

namespace Velo.Presentation.Data
{
    [Serializable]
    public sealed class SavedCustomRouteEntry
    {
        public string Id = string.Empty;
        public string Name = string.Empty;
        public string RouteHash = string.Empty;
        public float DistanceKm;
        public float ElevationGainMeters;
        public float MaxGradePercent;
        public string SourceKind = "2D Map"; // "2D Map", "GPX", "FIT"
        public string PackageFilePath = string.Empty;
        public string CreatedIsoDate = string.Empty;
    }

    [Serializable]
    public sealed class SavedRoutesIndex
    {
        public int SchemaVersion = 1;
        public List<SavedCustomRouteEntry> Entries = new List<SavedCustomRouteEntry>();
    }

    /// <summary>
    /// Manages the user's "Mes Parcours" library:
    /// - Saves/loads full RoutePackages (with cached DEM relief + OSM biomes) for < 0.3 s offline reloads
    /// - Auto-discovers `.gpx` and `.fit` files placed in `~/Documents/VELO/Routes/`
    /// - Supports 1-click native macOS Finder file import for `.gpx` and `.fit` tracks
    /// </summary>
    public sealed class CustomRoutesLibrary
    {
        private readonly string _libraryDir;
        private readonly string _indexPath;
        private readonly string _userImportFolder;
        private SavedRoutesIndex _index = new SavedRoutesIndex();

        public IReadOnlyList<SavedCustomRouteEntry> Entries => _index.Entries;
        public string UserImportFolder => _userImportFolder;

        public CustomRoutesLibrary(string libraryDir, string userImportFolder = null)
        {
            _libraryDir = libraryDir;
            _indexPath = Path.Combine(_libraryDir, "custom_routes_index.json");
            _userImportFolder = !string.IsNullOrEmpty(userImportFolder)
                ? userImportFolder
                : ResolveDefaultUserRoutesFolder();

            if (!Directory.Exists(_libraryDir)) Directory.CreateDirectory(_libraryDir);
            try
            {
                if (!string.IsNullOrEmpty(_userImportFolder) && !Directory.Exists(_userImportFolder))
                {
                    Directory.CreateDirectory(_userImportFolder);
                }
            }
            catch (Exception)
            {
                // Ignore if Documents folder is restricted
            }

            LoadIndex();
        }

        public static string ResolveDefaultUserRoutesFolder()
        {
            try
            {
                string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                if (!string.IsNullOrEmpty(docs))
                {
                    return Path.Combine(docs, "VELO", "Routes");
                }
            }
            catch (Exception)
            {
                // Fallback
            }
            return Path.Combine(Application.persistentDataPath, "Routes");
        }

        public void LoadIndex()
        {
            if (!File.Exists(_indexPath))
            {
                _index = new SavedRoutesIndex();
                return;
            }

            try
            {
                string json = File.ReadAllText(_indexPath);
                SavedRoutesIndex loaded = JsonUtility.FromJson<SavedRoutesIndex>(json);
                if (loaded != null && loaded.Entries != null)
                {
                    _index = loaded;
                }
                else
                {
                    _index = new SavedRoutesIndex();
                }
            }
            catch (Exception)
            {
                _index = new SavedRoutesIndex();
            }
        }

        public SavedCustomRouteEntry SaveRoutePackage(RoutePackage package, string sourceKind = "2D Map")
        {
            if (package == null || package.Summary == null || package.TrackPoints == null || package.TrackPoints.Count < 2)
            {
                throw new ArgumentException("RoutePackage must contain at least 2 trackpoints.", nameof(package));
            }

            string hash = !string.IsNullOrEmpty(package.Summary.RouteHash)
                ? package.Summary.RouteHash
                : Guid.NewGuid().ToString("N").Substring(0, 12);
            string id = $"custom_{hash}";
            string pkgPath = Path.Combine(_libraryDir, $"{id}.json");

            string json = JsonUtility.ToJson(package, prettyPrint: false);
            File.WriteAllText(pkgPath, json);

            SavedCustomRouteEntry entry = new SavedCustomRouteEntry
            {
                Id = id,
                Name = string.IsNullOrWhiteSpace(package.Summary.Name) ? "Parcours Personnalisé" : package.Summary.Name.Trim(),
                RouteHash = hash,
                DistanceKm = (float)(package.Summary.TotalDistanceMeters * 0.001),
                ElevationGainMeters = (float)package.Summary.ElevationGainMeters,
                MaxGradePercent = package.Summary.MaxGrade * 100.0f,
                SourceKind = sourceKind,
                PackageFilePath = pkgPath,
                CreatedIsoDate = DateTime.UtcNow.ToString("yyyy-MM-dd")
            };

            int existingIdx = -1;
            for (int i = 0; i < _index.Entries.Count; i++)
            {
                if (string.Equals(_index.Entries[i].Id, id, StringComparison.Ordinal))
                {
                    existingIdx = i;
                    break;
                }
            }

            if (existingIdx >= 0) _index.Entries[existingIdx] = entry;
            else _index.Entries.Insert(0, entry);

            FlushIndex();
            return entry;
        }

        public bool TryLoadRoutePackage(string entryId, out RoutePackage package)
        {
            package = null;
            for (int i = 0; i < _index.Entries.Count; i++)
            {
                SavedCustomRouteEntry e = _index.Entries[i];
                if (string.Equals(e.Id, entryId, StringComparison.Ordinal) && File.Exists(e.PackageFilePath))
                {
                    try
                    {
                        string json = File.ReadAllText(e.PackageFilePath);
                        package = JsonUtility.FromJson<RoutePackage>(json);
                        return package != null && package.TrackPoints != null && package.TrackPoints.Count >= 2;
                    }
                    catch (Exception)
                    {
                        package = null;
                        return false;
                    }
                }
            }
            return false;
        }

        public bool DeleteEntry(string entryId)
        {
            for (int i = 0; i < _index.Entries.Count; i++)
            {
                if (string.Equals(_index.Entries[i].Id, entryId, StringComparison.Ordinal))
                {
                    string path = _index.Entries[i].PackageFilePath;
                    if (!string.IsNullOrEmpty(path) && File.Exists(path))
                    {
                        try { File.Delete(path); } catch (Exception) { }
                    }
                    _index.Entries.RemoveAt(i);
                    FlushIndex();
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Imports a `.gpx` or `.fit` file from disk into the custom routes library.
        /// </summary>
        public SavedCustomRouteEntry ImportRouteFile(string filePath, out RoutePackage importedPackage)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                throw new FileNotFoundException("Fichier GPX/FIT introuvable.", filePath);
            }

            string ext = Path.GetExtension(filePath).ToLowerInvariant();
            string kind;
            if (ext == ".fit")
            {
                importedPackage = FitRouteImporter.ImportFromBytes(
                    File.ReadAllBytes(filePath),
                    Path.GetFileNameWithoutExtension(filePath));
                kind = "FIT";
            }
            else if (ext == ".gpx")
            {
                importedPackage = GpxRouteImporter.ImportFromFile(filePath);
                kind = "GPX";
            }
            else
            {
                throw new NotSupportedException($"Format non supporté : {ext} (utilise .gpx ou .fit)");
            }

            return SaveRoutePackage(importedPackage, kind);
        }

        /// <summary>
        /// Scans `~/Documents/VELO/Routes/` for any new `.gpx` or `.fit` files and imports them automatically.
        /// </summary>
        public int ScanUserImportFolder()
        {
            if (string.IsNullOrEmpty(_userImportFolder) || !Directory.Exists(_userImportFolder))
            {
                return 0;
            }

            int added = 0;
            string[] files = Directory.GetFiles(_userImportFolder);
            for (int i = 0; i < files.Length; i++)
            {
                string f = files[i];
                string ext = Path.GetExtension(f).ToLowerInvariant();
                if (ext != ".gpx" && ext != ".fit") continue;
                try
                {
                    int before = _index.Entries.Count;
                    ImportRouteFile(f, out _);
                    if (_index.Entries.Count > before) added++;
                }
                catch (Exception)
                {
                    // Skip malformed file without blocking other routes
                }
            }
            return added;
        }

        /// <summary>
        /// Opens the native macOS Finder file dialog restricted to `.gpx` and `.fit` files.
        /// Returns the chosen path, or empty string if cancelled / unsupported platform.
        /// </summary>
        public static string TryOpenMacOsGpxFitFilePicker()
        {
#if UNITY_STANDALONE_OSX || UNITY_EDITOR_OSX
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo
                {
                    FileName = "/usr/bin/osascript",
                    Arguments = "-e 'POSIX path of (choose file with prompt \"Choisir un fichier .GPX ou .FIT pour VELO\" of type {\"gpx\", \"fit\", \"public.xml\"})'",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using (Process proc = Process.Start(psi))
                {
                    if (proc == null) return string.Empty;
                    string output = proc.StandardOutput.ReadToEnd();
                    proc.WaitForExit(30000);
                    if (proc.ExitCode == 0 && !string.IsNullOrWhiteSpace(output))
                    {
                        return output.Trim();
                    }
                }
            }
            catch (Exception)
            {
                // User cancelled or sandboxing prevented osascript
            }
#endif
            return string.Empty;
        }

        private void FlushIndex()
        {
            string tmp = _indexPath + ".tmp";
            File.WriteAllText(tmp, JsonUtility.ToJson(_index, prettyPrint: true));
            if (File.Exists(_indexPath)) File.Delete(_indexPath);
            File.Move(tmp, _indexPath);
        }
    }
}
