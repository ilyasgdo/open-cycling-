using System;
using System.IO;
using UnityEngine;
using Velo.Core.Data;

namespace Velo.Presentation.Data
{
    /// <summary>
    /// Persists the cyclist's physiological profile (weight, height, FTP, HR, trainer difficulty,
    /// units, power smoothing, and All-Time MMP PRs) as versioned JSON (`velo_profile.json`).
    /// </summary>
    public sealed class CyclistProfileStore
    {
        private readonly string _filePath;

        public string FilePath => _filePath;

        public CyclistProfileStore(string filePath)
        {
            _filePath = filePath;
        }

        public CyclistProfileData LoadOrDefault()
        {
            if (string.IsNullOrEmpty(_filePath) || !File.Exists(_filePath))
            {
                CyclistProfileData def = new CyclistProfileData();
                def.ClampToValidRanges();
                return def;
            }

            try
            {
                string json = File.ReadAllText(_filePath);
                CyclistProfileData loaded = JsonUtility.FromJson<CyclistProfileData>(json);
                if (loaded == null)
                {
                    loaded = new CyclistProfileData();
                }
                loaded.ClampToValidRanges();
                return loaded;
            }
            catch (Exception)
            {
                CyclistProfileData fallback = new CyclistProfileData();
                fallback.ClampToValidRanges();
                return fallback;
            }
        }

        public void Save(CyclistProfileData profile)
        {
            if (profile == null || string.IsNullOrEmpty(_filePath))
            {
                return;
            }

            profile.ClampToValidRanges();
            string dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string tmp = _filePath + ".tmp";
            File.WriteAllText(tmp, JsonUtility.ToJson(profile, prettyPrint: true));
            if (File.Exists(_filePath))
            {
                File.Delete(_filePath);
            }
            File.Move(tmp, _filePath);
        }
    }
}
