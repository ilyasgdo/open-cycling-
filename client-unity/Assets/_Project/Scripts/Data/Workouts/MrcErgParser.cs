using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Velo.Core.Data.Workouts
{
    /// <summary>
    /// Native .mrc (% FTP) and .erg (absolute Watts with optional FTP scaling) workout parser &amp; serializer [V1].
    /// </summary>
    public static class MrcErgParser
    {
        public static WorkoutDefinition Parse(string content, bool isErgAbsoluteWatts, float riderFtpWatts = 250.0f)
        {
            if (string.IsNullOrWhiteSpace(content))
            {
                throw new ArgumentException("MRC/ERG content is empty.", nameof(content));
            }

            WorkoutDefinition workout = new WorkoutDefinition
            {
                Name = isErgAbsoluteWatts ? "Imported ERG Workout" : "Imported MRC Workout",
                Category = isErgAbsoluteWatts ? "ERG" : "MRC"
            };

            string activeSection = string.Empty;
            float headerFtp = riderFtpWatts;
            List<(float minutes, float value)> points = new List<(float, float)>(64);

            using (StringReader sr = new StringReader(content))
            {
                string line;
                while ((line = sr.ReadLine()) != null)
                {
                    string trimmed = line.Trim();
                    if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith(";") || trimmed.StartsWith("#"))
                    {
                        continue;
                    }

                    if (trimmed.StartsWith("[") && trimmed.EndsWith("]"))
                    {
                        activeSection = trimmed.ToUpperInvariant();
                        continue;
                    }

                    if (activeSection == "[COURSE HEADER]")
                    {
                        int eq = trimmed.IndexOf('=');
                        if (eq > 0)
                        {
                            string key = trimmed.Substring(0, eq).Trim().ToUpperInvariant();
                            string val = trimmed.Substring(eq + 1).Trim();
                            if (key == "FILE NAME" || key == "DESCRIPTION")
                            {
                                if (key == "FILE NAME" && !string.IsNullOrEmpty(val)) workout.Name = val;
                                else if (key == "DESCRIPTION") workout.Description = val;
                            }
                            else if (key == "FTP" && float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsedFtp) && parsedFtp > 40f)
                            {
                                headerFtp = parsedFtp;
                            }
                        }
                    }
                    else if (activeSection == "[COURSE DATA]")
                    {
                        string[] parts = trimmed.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length >= 2
                            && float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float min)
                            && float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float val))
                        {
                            points.Add((min, val));
                        }
                    }
                }
            }

            if (points.Count < 2)
            {
                throw new InvalidDataException("MRC/ERG file must contain at least 2 [COURSE DATA] points.");
            }

            for (int i = 0; i < points.Count - 1; i++)
            {
                float durSec = (points[i + 1].minutes - points[i].minutes) * 60.0f;
                if (durSec <= 0.5f) continue;

                float startRatio = isErgAbsoluteWatts
                    ? (headerFtp > 1f ? points[i].value / headerFtp : points[i].value / 250f)
                    : points[i].value / 100.0f;
                float endRatio = isErgAbsoluteWatts
                    ? (headerFtp > 1f ? points[i + 1].value / headerFtp : points[i + 1].value / 250f)
                    : points[i + 1].value / 100.0f;

                WorkoutBlockType type = Math.Abs(endRatio - startRatio) < 0.005f
                    ? WorkoutBlockType.SteadyState
                    : (endRatio > startRatio ? WorkoutBlockType.Ramp : WorkoutBlockType.Cooldown);

                workout.Blocks.Add(new WorkoutBlock
                {
                    Type = type,
                    DurationSeconds = durSec,
                    StartPowerRatio = startRatio,
                    EndPowerRatio = endRatio,
                    IsAbsoluteWatts = false
                });
            }

            return workout;
        }

        public static string SerializeToMrc(WorkoutDefinition workout)
        {
            if (workout == null) throw new ArgumentNullException(nameof(workout));
            StringBuilder sb = new StringBuilder(512);
            sb.AppendLine("[COURSE HEADER]");
            sb.AppendLine("VERSION = 2");
            sb.AppendLine("UNITS = ENGLISH");
            sb.Append("DESCRIPTION = ").AppendLine(workout.Description ?? workout.Name);
            sb.Append("FILE NAME = ").AppendLine(workout.Name);
            sb.AppendLine("MINUTES PERCENT");
            sb.AppendLine("[END COURSE HEADER]");
            sb.AppendLine("[COURSE DATA]");

            float elapsedMin = 0.0f;
            for (int i = 0; i < workout.Blocks.Count; i++)
            {
                WorkoutBlock b = workout.Blocks[i];
                float durMin = b.DurationSeconds / 60.0f;
                float p0 = b.StartPowerRatio * 100.0f;
                float p1 = b.EndPowerRatio * 100.0f;
                sb.AppendFormat(CultureInfo.InvariantCulture, "{0:F2}\t{1:F1}\n", elapsedMin, p0);
                elapsedMin += durMin;
                sb.AppendFormat(CultureInfo.InvariantCulture, "{0:F2}\t{1:F1}\n", elapsedMin, p1);
            }

            sb.AppendLine("[END COURSE DATA]");
            return sb.ToString();
        }
    }
}
