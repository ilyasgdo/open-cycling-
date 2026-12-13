using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Xml;

namespace Velo.Core.Data.Workouts
{
    /// <summary>
    /// Native Zwift .zwo XML parser &amp; serializer supporting Warmup, Cooldown, SteadyState,
    /// Ramp, IntervalsT, FreeRide, Cadence targets, and timestamped TextEvents.
    /// </summary>
    public static class ZwoParser
    {
        public static WorkoutDefinition ParseFromFile(string filePath)
        {
            return ParseFromXml(File.ReadAllText(filePath, Encoding.UTF8));
        }

        public static WorkoutDefinition ParseFromXml(string xml)
        {
            if (string.IsNullOrWhiteSpace(xml))
            {
                throw new ArgumentException("ZWO XML content is empty.", nameof(xml));
            }

            XmlDocument doc = new XmlDocument { XmlResolver = null };
            doc.LoadXml(xml);

            WorkoutDefinition workout = new WorkoutDefinition();
            workout.Name = ReadChildText(doc, "name", "Imported ZWO Workout");
            workout.Author = ReadChildText(doc, "author", "Unknown");
            workout.Description = ReadChildText(doc, "description", string.Empty);
            workout.Category = ReadChildText(doc, "category", "Imported");

            XmlNodeList workoutNodes = doc.GetElementsByTagName("workout");
            if (workoutNodes.Count == 0)
            {
                throw new InvalidDataException("ZWO XML is missing <workout> element.");
            }

            XmlNode container = workoutNodes[0];
            for (int i = 0; i < container.ChildNodes.Count; i++)
            {
                XmlNode node = container.ChildNodes[i];
                if (node.NodeType != XmlNodeType.Element) continue;

                string tag = node.LocalName;
                if (tag.Equals("Warmup", StringComparison.OrdinalIgnoreCase))
                {
                    WorkoutBlock b = new WorkoutBlock
                    {
                        Type = WorkoutBlockType.Warmup,
                        DurationSeconds = ReadFloatAttr(node, "Duration", 300f),
                        StartPowerRatio = ReadFloatAttr(node, "PowerLow", 0.45f),
                        EndPowerRatio = ReadFloatAttr(node, "PowerHigh", 0.75f),
                        TargetCadenceRpm = ReadIntAttr(node, "Cadence", 0)
                    };
                    ParseTextEvents(node, b);
                    workout.Blocks.Add(b);
                }
                else if (tag.Equals("Cooldown", StringComparison.OrdinalIgnoreCase))
                {
                    WorkoutBlock b = new WorkoutBlock
                    {
                        Type = WorkoutBlockType.Cooldown,
                        DurationSeconds = ReadFloatAttr(node, "Duration", 300f),
                        StartPowerRatio = ReadFloatAttr(node, "PowerHigh", 0.65f),
                        EndPowerRatio = ReadFloatAttr(node, "PowerLow", 0.40f),
                        TargetCadenceRpm = ReadIntAttr(node, "Cadence", 0)
                    };
                    ParseTextEvents(node, b);
                    workout.Blocks.Add(b);
                }
                else if (tag.Equals("Ramp", StringComparison.OrdinalIgnoreCase))
                {
                    WorkoutBlock b = new WorkoutBlock
                    {
                        Type = WorkoutBlockType.Ramp,
                        DurationSeconds = ReadFloatAttr(node, "Duration", 180f),
                        StartPowerRatio = ReadFloatAttr(node, "PowerLow", 0.50f),
                        EndPowerRatio = ReadFloatAttr(node, "PowerHigh", 1.00f),
                        TargetCadenceRpm = ReadIntAttr(node, "Cadence", 0)
                    };
                    ParseTextEvents(node, b);
                    workout.Blocks.Add(b);
                }
                else if (tag.Equals("SteadyState", StringComparison.OrdinalIgnoreCase))
                {
                    float p = ReadFloatAttr(node, "Power", 0.75f);
                    WorkoutBlock b = new WorkoutBlock
                    {
                        Type = WorkoutBlockType.SteadyState,
                        DurationSeconds = ReadFloatAttr(node, "Duration", 120f),
                        StartPowerRatio = p,
                        EndPowerRatio = p,
                        TargetCadenceRpm = ReadIntAttr(node, "Cadence", 0)
                    };
                    ParseTextEvents(node, b);
                    workout.Blocks.Add(b);
                }
                else if (tag.Equals("IntervalsT", StringComparison.OrdinalIgnoreCase))
                {
                    int repeat = Math.Max(1, ReadIntAttr(node, "Repeat", 1));
                    float onDur = ReadFloatAttr(node, "OnDuration", 60f);
                    float offDur = ReadFloatAttr(node, "OffDuration", 60f);
                    float onPower = ReadFloatAttr(node, "OnPower", 1.05f);
                    float offPower = ReadFloatAttr(node, "OffPower", 0.55f);
                    int onCad = ReadIntAttr(node, "Cadence", 0);
                    int offCad = ReadIntAttr(node, "CadenceResting", 0);

                    for (int r = 0; r < repeat; r++)
                    {
                        WorkoutBlock onBlock = new WorkoutBlock
                        {
                            Type = WorkoutBlockType.SteadyState,
                            DurationSeconds = onDur,
                            StartPowerRatio = onPower,
                            EndPowerRatio = onPower,
                            TargetCadenceRpm = onCad
                        };
                        if (r == 0) ParseTextEvents(node, onBlock);
                        workout.Blocks.Add(onBlock);

                        if (offDur > 0.0f)
                        {
                            workout.Blocks.Add(new WorkoutBlock
                            {
                                Type = WorkoutBlockType.SteadyState,
                                DurationSeconds = offDur,
                                StartPowerRatio = offPower,
                                EndPowerRatio = offPower,
                                TargetCadenceRpm = offCad
                            });
                        }
                    }
                }
                else if (tag.Equals("FreeRide", StringComparison.OrdinalIgnoreCase))
                {
                    WorkoutBlock b = new WorkoutBlock
                    {
                        Type = WorkoutBlockType.FreeRide,
                        DurationSeconds = ReadFloatAttr(node, "Duration", 300f),
                        TargetCadenceRpm = ReadIntAttr(node, "Cadence", 0)
                    };
                    ParseTextEvents(node, b);
                    workout.Blocks.Add(b);
                }
            }

            if (workout.Blocks.Count == 0)
            {
                throw new InvalidDataException("ZWO workout contains no valid blocks.");
            }

            return workout;
        }

        public static string SerializeToXml(WorkoutDefinition workout)
        {
            if (workout == null) throw new ArgumentNullException(nameof(workout));
            StringBuilder sb = new StringBuilder(1024);
            sb.AppendLine("<workout_file>");
            sb.Append("  <author>").Append(EscapeXml(workout.Author)).AppendLine("</author>");
            sb.Append("  <name>").Append(EscapeXml(workout.Name)).AppendLine("</name>");
            sb.Append("  <description>").Append(EscapeXml(workout.Description)).AppendLine("</description>");
            sb.AppendLine("  <sportType>bike</sportType>");
            sb.AppendLine("  <workout>");

            for (int i = 0; i < workout.Blocks.Count; i++)
            {
                WorkoutBlock b = workout.Blocks[i];
                string dur = b.DurationSeconds.ToString("F0", CultureInfo.InvariantCulture);
                string cadAttr = b.TargetCadenceRpm > 0 ? $" Cadence=\"{b.TargetCadenceRpm}\"" : string.Empty;

                switch (b.Type)
                {
                    case WorkoutBlockType.Warmup:
                        sb.Append($"    <Warmup Duration=\"{dur}\" PowerLow=\"{F(b.StartPowerRatio)}\" PowerHigh=\"{F(b.EndPowerRatio)}\"{cadAttr}");
                        break;
                    case WorkoutBlockType.Cooldown:
                        sb.Append($"    <Cooldown Duration=\"{dur}\" PowerHigh=\"{F(b.StartPowerRatio)}\" PowerLow=\"{F(b.EndPowerRatio)}\"{cadAttr}");
                        break;
                    case WorkoutBlockType.Ramp:
                        sb.Append($"    <Ramp Duration=\"{dur}\" PowerLow=\"{F(b.StartPowerRatio)}\" PowerHigh=\"{F(b.EndPowerRatio)}\"{cadAttr}");
                        break;
                    case WorkoutBlockType.FreeRide:
                        sb.Append($"    <FreeRide Duration=\"{dur}\"{cadAttr}");
                        break;
                    default:
                        sb.Append($"    <SteadyState Duration=\"{dur}\" Power=\"{F(b.StartPowerRatio)}\"{cadAttr}");
                        break;
                }

                if (b.TextEvents != null && b.TextEvents.Count > 0)
                {
                    sb.AppendLine(">");
                    for (int t = 0; t < b.TextEvents.Count; t++)
                    {
                        WorkoutTextEvent te = b.TextEvents[t];
                        sb.AppendLine($"      <textevent timeoffset=\"{te.TimeOffsetSeconds.ToString("F0", CultureInfo.InvariantCulture)}\" message=\"{EscapeXml(te.Message)}\"/>");
                    }
                    sb.AppendLine($"    </{GetZwoTag(b.Type)}>");
                }
                else
                {
                    sb.AppendLine("/>");
                }
            }

            sb.AppendLine("  </workout>");
            sb.AppendLine("</workout_file>");
            return sb.ToString();
        }

        private static void ParseTextEvents(XmlNode parent, WorkoutBlock block)
        {
            for (int i = 0; i < parent.ChildNodes.Count; i++)
            {
                XmlNode c = parent.ChildNodes[i];
                if (c.NodeType == XmlNodeType.Element && c.LocalName.Equals("textevent", StringComparison.OrdinalIgnoreCase))
                {
                    string msg = c.Attributes?["message"]?.Value;
                    if (!string.IsNullOrWhiteSpace(msg))
                    {
                        block.TextEvents.Add(new WorkoutTextEvent
                        {
                            TimeOffsetSeconds = ReadFloatAttr(c, "timeoffset", 0f),
                            Message = msg.Trim(),
                            DurationSeconds = ReadFloatAttr(c, "duration", 8f)
                        });
                    }
                }
            }
        }

        private static string GetZwoTag(WorkoutBlockType type)
        {
            switch (type)
            {
                case WorkoutBlockType.Warmup: return "Warmup";
                case WorkoutBlockType.Cooldown: return "Cooldown";
                case WorkoutBlockType.Ramp: return "Ramp";
                case WorkoutBlockType.FreeRide: return "FreeRide";
                default: return "SteadyState";
            }
        }

        private static string F(float val) => val.ToString("0.###", CultureInfo.InvariantCulture);

        private static string ReadChildText(XmlDocument doc, string tagName, string fallback)
        {
            XmlNodeList list = doc.GetElementsByTagName(tagName);
            return list.Count > 0 && !string.IsNullOrWhiteSpace(list[0].InnerText) ? list[0].InnerText.Trim() : fallback;
        }

        private static float ReadFloatAttr(XmlNode node, string name, float fallback)
        {
            string val = node.Attributes?[name]?.Value;
            return float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed) ? parsed : fallback;
        }

        private static int ReadIntAttr(XmlNode node, string name, int fallback)
        {
            string val = node.Attributes?[name]?.Value;
            return int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) ? parsed : fallback;
        }

        private static string EscapeXml(string s)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        }
    }
}
