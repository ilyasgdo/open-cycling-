using System;
using System.IO;
using Velo.Core.Data.Workouts;

namespace Velo.Presentation.Workouts
{
    /// <summary>
    /// Backing model for the Visual Workout Creator [V1]:
    /// add, resize, reorder, remove blocks, compute live TSS/IF preview, and export .zwo / .mrc.
    /// </summary>
    public sealed class WorkoutEditorModel
    {
        public WorkoutDefinition CurrentWorkout { get; private set; } = new WorkoutDefinition { Name = "Custom Session" };

        public void Reset(string name = "Custom Session")
        {
            CurrentWorkout = new WorkoutDefinition { Name = name };
        }

        public WorkoutBlock AddBlock(
            WorkoutBlockType type,
            float durationSeconds,
            float startPowerRatio,
            float endPowerRatio,
            int targetCadenceRpm = 0)
        {
            WorkoutBlock block = new WorkoutBlock
            {
                Type = type,
                DurationSeconds = Math.Max(10.0f, durationSeconds),
                StartPowerRatio = Math.Clamp(startPowerRatio, 0.25f, 2.50f),
                EndPowerRatio = Math.Clamp(endPowerRatio, 0.25f, 2.50f),
                TargetCadenceRpm = Math.Clamp(targetCadenceRpm, 0, 140)
            };
            CurrentWorkout.Blocks.Add(block);
            return block;
        }

        public void ResizeBlock(int index, float newDurationSeconds, float newStartRatio, float newEndRatio)
        {
            if (index < 0 || index >= CurrentWorkout.Blocks.Count) return;
            WorkoutBlock b = CurrentWorkout.Blocks[index];
            b.DurationSeconds = Math.Max(10.0f, newDurationSeconds);
            b.StartPowerRatio = Math.Clamp(newStartRatio, 0.25f, 2.50f);
            b.EndPowerRatio = Math.Clamp(newEndRatio, 0.25f, 2.50f);
        }

        public void MoveBlock(int fromIndex, int toIndex)
        {
            int count = CurrentWorkout.Blocks.Count;
            if (fromIndex < 0 || fromIndex >= count || toIndex < 0 || toIndex >= count || fromIndex == toIndex) return;
            WorkoutBlock item = CurrentWorkout.Blocks[fromIndex];
            CurrentWorkout.Blocks.RemoveAt(fromIndex);
            CurrentWorkout.Blocks.Insert(toIndex, item);
        }

        public void RemoveBlock(int index)
        {
            if (index < 0 || index >= CurrentWorkout.Blocks.Count) return;
            CurrentWorkout.Blocks.RemoveAt(index);
        }

        public void ExportZwoToFile(string filePath)
        {
            string xml = ZwoParser.SerializeToXml(CurrentWorkout);
            File.WriteAllText(filePath, xml);
        }

        public void ExportMrcToFile(string filePath)
        {
            string mrc = MrcErgParser.SerializeToMrc(CurrentWorkout);
            File.WriteAllText(filePath, mrc);
        }
    }
}
