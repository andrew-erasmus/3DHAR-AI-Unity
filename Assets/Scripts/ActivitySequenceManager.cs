// ActivitySequenceManager.cs

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq; // Required for .Select() and .ToList()
using TMPro;
using UnityEngine;

namespace StarterAssets
{
    // Inner class to hold data for a single activity event (original or new)
    public class ActivityEvent
    {
        public DateTime Timestamp { get; set; }
        public string SensorID { get; set; }
        public string SensorValue { get; set; } // Will be "ON", "OFF", "OPEN", "CLOSE" or other states
        public string GroundTruthLabel { get; set; } // This is also the recorded activity label
        public string PredictionLabel { get; set; } // Loaded from the new CSV file
    }

    // New inner class to hold manually recorded events temporarily
    public class ManualActivityEvent
    {
        public string SensorID { get; set; }
        public string SensorValue { get; set; } // Will be "ON", "OFF", "OPEN", "CLOSE"
        public string GroundTruthLabel { get; set; } // The activity selected by the user

        public ManualActivityEvent(string sensorID, string sensorValue, string groundTruthLabel)
        {
            SensorID = sensorID;
            SensorValue = sensorValue;
            GroundTruthLabel = groundTruthLabel;
        }
    }

    public class ActivitySequenceManager : MonoBehaviour
    {
        [Header("Data Source")]
        [Tooltip("Path to the activity log file (e.g., 'activity_log.csv' in StreamingAssets)")]
        // Updated to accept the new file format
        public string activityLogFileName = "";
        [Tooltip("Path to the CSV file mapping SensorIDs to World Coordinates (e.g., 'sensor_coordinates.csv' in StreamingAssets)")]
        public string sensorCoordinatesFileName = "";
        [Tooltip("Path to a text file containing a list of activity classes (e.g., 'ActivityClasses.txt' in StreamingAssets)")]
        public string activityClassesFileName = "";

        [Header("UI References")]
        public TextMeshProUGUI actualActivityText;
        public TextMeshProUGUI predictedActivityText;

        [Header("Event Processing")]
        [Tooltip("Number of seconds to debounce consecutive events from the same sensor.")]
        public float debounceTime = 2.0f;

        private Dictionary<string, DateTime> _lastSensorEventTimes = new Dictionary<string, DateTime>();
        private List<ActivityEvent> _fullActivityLog = new List<ActivityEvent>(); // Stores ALL raw events from the original file
        private List<ActivityEvent> _fullProcessedVisitOrder = new List<ActivityEvent>(); // Debounced sequence for agent movement
        private int _currentVisitIndex = 0;

        [HideInInspector] public string actualActivityLabel = "N/A";
        [HideInInspector] public string predictedActivityLabel = "N/A";
        [HideInInspector] public string colorCode = "#FFFFFF";

        // Public list to hold all activity classes (for dropdown)
        public List<string> ActivityClasses { get; private set; } = new List<string>();

        // Public getter for the full raw activity log
        public List<ActivityEvent> FullActivityLog => _fullActivityLog;

        void Awake()
        {
            if (actualActivityText == null || predictedActivityText == null)
            {
                Debug.LogError("[ActivitySequenceManager] UI TextMeshProUGUI references are not set!");
            }
        }

        public void LoadData(AgentController agentController)
        {
            // Reset state
            _lastSensorEventTimes.Clear();
            _fullActivityLog.Clear(); // Clear raw log on new load
            _fullProcessedVisitOrder.Clear();
            _currentVisitIndex = 0;
            actualActivityLabel = "N/A";
            predictedActivityLabel = "N/A";
            UpdateLabels(); // Call UpdateLabels()

            // Load sensor coordinates first, as they are needed for processing the activity log
            LoadSensorCoordinates(agentController);

            // Load activity log and process it into _fullProcessedVisitOrder
            LoadActivityLog(agentController);

            // Extract activity classes from the loaded log for the dropdown
            ExtractActivityClasses(activityClassesFileName);
            Debug.Log($"[ActivitySequenceManager] Loaded {ActivityClasses.Count} activity classes: {string.Join(", ", ActivityClasses)}");

            // Pass the processed visit order to the AgentController
            if (_fullProcessedVisitOrder.Count > 0)
            {
                agentController.SetVisitOrderAndReset(_fullProcessedVisitOrder.Select(e => e.SensorID).ToList());
            }
            else
            {
                Debug.LogError("[ActivitySequenceManager] Processed visit order is empty. Agent will not move.");
            }
        }

        private void LoadSensorCoordinates(AgentController agentController)
        {
            agentController.sensorCoordinates.Clear();
            // Use Application.streamingAssetsPath for files outside Resources folder
            string path = Path.Combine(Application.streamingAssetsPath, sensorCoordinatesFileName);

            if (File.Exists(path))
            {
                string[] lines = File.ReadAllLines(path);
                foreach (string line in lines.Skip(1)) // Skip header row
                {
                    string[] parts = line.Split(',');
                    if (parts.Length >= 4 && float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float x) &&
                        float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float y) &&
                        float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float z))
                    {
                        agentController.sensorCoordinates[parts[0]] = new Vector3(x, y, z);
                    }
                }
                Debug.Log($"[ActivitySequenceManager] Loaded {agentController.sensorCoordinates.Count} sensor coordinates from {path}.");
            }
            else
            {
                Debug.LogError($"[ActivitySequenceManager] Sensor coordinates file not found at: {path}. Please check the path.");
            }
        }

        private void LoadActivityLog(AgentController agentController)
        {
            string path = Path.Combine(Application.streamingAssetsPath, activityLogFileName);

            if (File.Exists(path))
            {
                string[] lines = File.ReadAllLines(path);
                foreach (string line in lines.Skip(1)) // Skip header row
                {
                    string[] parts = line.Split(',');
                    if (parts.Length >= 5) // Now expecting timestamp,sensor,sensor_value,ground_truth_label,prediction_label
                    {
                        DateTime timestamp;
                        // Timestamp format from aruba_predictions_fold_1.csv is different
                        if (!DateTime.TryParseExact(parts[0], "yyyy-MM-dd HH:mm:ss.ffffff", CultureInfo.InvariantCulture, DateTimeStyles.None, out timestamp))
                        {
                            Debug.LogWarning($"[ActivitySequenceManager] Could not parse timestamp '{parts[0]}'. Skipping line: {line}");
                            continue;
                        }

                        // Convert numeric sensor values to strings
                        string sensorValue = parts[2];
                        if (sensorValue == "1.0")
                        {
                            sensorValue = "ON";
                        }
                        else if (sensorValue == "-1.0")
                        {
                            sensorValue = "OFF";
                        }

                        ActivityEvent logEvent = new ActivityEvent
                        {
                            Timestamp = timestamp,
                            SensorID = parts[1],
                            SensorValue = sensorValue,
                            GroundTruthLabel = parts[3],
                            PredictionLabel = parts.Length > 4 ? parts[4] : parts[3]
                        };
                        _fullActivityLog.Add(logEvent); // Add to raw log

                        // Apply debouncing for the processed visit order (for agent movement)
                        if (!string.IsNullOrEmpty(logEvent.SensorID))
                        {
                            if (!_lastSensorEventTimes.ContainsKey(logEvent.SensorID) || (logEvent.Timestamp - _lastSensorEventTimes[logEvent.SensorID]).TotalSeconds > debounceTime)
                            {
                                _fullProcessedVisitOrder.Add(logEvent);
                                _lastSensorEventTimes[logEvent.SensorID] = logEvent.Timestamp;
                            }
                        }
                    }
                    else
                    {
                        Debug.LogWarning($"[ActivitySequenceManager] Invalid line format in activity log: {line}");
                    }
                }
                Debug.Log($"[ActivitySequenceManager] Loaded {_fullActivityLog.Count} raw activity events from {path} and processed {_fullProcessedVisitOrder.Count} unique visits.");
            }
            else
            {
                Debug.LogError($"[ActivitySequenceManager] Activity log file not found at: {path}.");
            }
        }

        private void ExtractActivityClasses(string activityClassesFileName)
        {
            ActivityClasses.Clear();
            string fullPath = System.IO.Path.Combine(Application.streamingAssetsPath, activityClassesFileName);

            if (!System.IO.File.Exists(fullPath))
            {
                Debug.Log($"Warning: The specified file '{fullPath}' was not found. Using default classes from log data.");
                // Fallback
                ActivityClasses = _fullActivityLog.Select(e => e.GroundTruthLabel).Distinct().OrderBy(l => l).ToList();
            }
            else
            {
                // Load activity classes from the file using the fullPath
                var classesFromFile = System.IO.File.ReadAllLines(fullPath)
                                                 .Select(l => l.Trim())
                                                 .Where(l => !string.IsNullOrEmpty(l))
                                                 .Distinct()
                                                 .OrderBy(l => l)
                                                 .ToList();

                // Add the loaded classes to the main list
                ActivityClasses.AddRange(classesFromFile);
            }

            // Ensure "Other" is always an option and is at the front
            if (ActivityClasses.Contains("Other"))
            {
                ActivityClasses.Remove("Other");
                ActivityClasses.Insert(0, "Other");
            }
        }

        public void SetCurrentVisitIndex(int index)
        {
            _currentVisitIndex = index;
            UpdateLabels();
        }

        private void UpdateLabels()
        {
            if (_currentVisitIndex >= 0 && _currentVisitIndex < _fullProcessedVisitOrder.Count)
            {
                ActivityEvent currentEvent = _fullProcessedVisitOrder[_currentVisitIndex];
                actualActivityLabel = currentEvent.GroundTruthLabel;
                predictedActivityLabel = currentEvent.PredictionLabel; // Use the prediction label from the loaded data

                if (string.Equals(actualActivityLabel, predictedActivityLabel, StringComparison.OrdinalIgnoreCase))
                {
                    colorCode = "#00FF00"; // Green
                }
                else
                {
                    colorCode = "#FF0000"; // Red
                }

                actualActivityText.text = $"<color={colorCode}>Actual Activity: <b>{actualActivityLabel}</b></color>";
                predictedActivityText.text = $"<color={colorCode}>Predicted Activity: <b>{predictedActivityLabel}</b></color>";
            }
            else
            {
                actualActivityLabel = "N/A";
                predictedActivityLabel = "N/A";
                actualActivityText.text = $"Actual Activity: N/A";
                predictedActivityText.text = $"Predicted Activity: N/A";
            }
        }

        // This method is called when the simulation ends to save the combined log
        public void SaveFinalLog(List<ManualActivityEvent> recordedActivities, int insertionProcessedIndex)
        {
            if (recordedActivities == null || recordedActivities.Count == 0)
            {
                Debug.Log("[ActivitySequenceManager] No manual activities were recorded. Skipping file save.");
                return;
            }

            Debug.Log($"[SaveFinalLog] Attempting to save {recordedActivities.Count} recorded activities.");
            Debug.Log($"[SaveFinalLog] Pause occurred at processed index: {insertionProcessedIndex}");

            // Determine the timestamp of the event in the _fullProcessedVisitOrder where the pause occurred
            DateTime timestampAtPauseInProcessedLog = DateTime.MinValue;
            if (insertionProcessedIndex >= 0 && insertionProcessedIndex < _fullProcessedVisitOrder.Count)
            {
                timestampAtPauseInProcessedLog = _fullProcessedVisitOrder[insertionProcessedIndex].Timestamp;
                Debug.Log($"[SaveFinalLog] Timestamp at pause in processed log: {timestampAtPauseInProcessedLog}");
            }
            else if (insertionProcessedIndex == _fullProcessedVisitOrder.Count)
            {
                // If paused at the very end of the processed sequence
                if (_fullProcessedVisitOrder.Count > 0)
                {
                    timestampAtPauseInProcessedLog = _fullProcessedVisitOrder[_fullProcessedVisitOrder.Count - 1].Timestamp;
                    Debug.Log($"[SaveFinalLog] Pause at end of processed log. Using last processed timestamp: {timestampAtPauseInProcessedLog}");
                }
                else
                {
                    // Edge case: processed list is empty, but somehow recorded activities. Use current time.
                    timestampAtPauseInProcessedLog = DateTime.Now;
                    Debug.Log($"[SaveFinalLog] Processed log empty. Using current DateTime.Now for pause timestamp: {timestampAtPauseInProcessedLog}");
                }
            }
            else // insertionProcessedIndex < 0 (paused before first processed event)
            {
                timestampAtPauseInProcessedLog = _fullActivityLog.Count > 0 ? _fullActivityLog[0].Timestamp : DateTime.Now;
                Debug.Log($"[SaveFinalLog] Pause before first processed event. Using first raw timestamp (or Now): {timestampAtPauseInProcessedLog}");
            }


            // Find the actual insertion index in the _fullActivityLog (raw log)
            // This is the index *before* which new events should be inserted.
            // We want to insert *after* the last event whose timestamp is <= timestampAtPauseInProcessedLog
            // and *before* the first event whose timestamp is > timestampAtPauseInProcessedLog.
            int actualInsertionIndexInFullLog = _fullActivityLog.Count; // Default to end
            for (int i = 0; i < _fullActivityLog.Count; i++)
            {
                if (_fullActivityLog[i].Timestamp > timestampAtPauseInProcessedLog)
                {
                    actualInsertionIndexInFullLog = i;
                    break;
                }
            }
            Debug.Log($"[SaveFinalLog] Determined actual insertion index in full raw log: {actualInsertionIndexInFullLog}");


            // Determine the start and end timestamps for interpolation from the original log
            DateTime interpolationStartTime;
            DateTime interpolationEndTime;

            if (actualInsertionIndexInFullLog == 0)
            {
                // If inserting at the very beginning of the full log
                interpolationStartTime = _fullActivityLog.Count > 0 ? _fullActivityLog[0].Timestamp.AddSeconds(-1) : DateTime.Now.AddMinutes(-1);
                interpolationEndTime = _fullActivityLog.Count > 0 ? _fullActivityLog[0].Timestamp : DateTime.Now;
                Debug.Log($"[SaveFinalLog] Inserting at beginning. Interpolation range: {interpolationStartTime} to {interpolationEndTime}");
            }
            else if (actualInsertionIndexInFullLog >= _fullActivityLog.Count)
            {
                // If inserting at or after the very end of the full log
                interpolationStartTime = _fullActivityLog.Count > 0 ? _fullActivityLog[_fullActivityLog.Count - 1].Timestamp : DateTime.Now.AddMinutes(-1);
                interpolationEndTime = interpolationStartTime.AddMinutes(1); // A sensible duration after the last event
                Debug.Log($"[SaveFinalLog] Inserting at end. Interpolation range: {interpolationStartTime} to {interpolationEndTime}");
            }
            else
            {
                // Normal case: interpolate between the event just before and the event at the insertion point
                interpolationStartTime = _fullActivityLog[actualInsertionIndexInFullLog - 1].Timestamp;
                interpolationEndTime = _fullActivityLog[actualInsertionIndexInFullLog].Timestamp;
                Debug.Log($"[SaveFinalLog] Normal insertion. Interpolation range: {interpolationStartTime} to {interpolationEndTime}");
            }

            // Ensure interpolationEndTime is always after interpolationStartTime, even for tiny gaps
            if (interpolationEndTime <= interpolationStartTime)
            {
                interpolationEndTime = interpolationStartTime.AddSeconds(1); // Ensure at least 1 second gap
                Debug.LogWarning($"[SaveFinalLog] Adjusted interpolationEndTime to {interpolationEndTime} because it was not greater than or equal to interpolationStartTime.");
            }


            // Calculate timestamps for new events
            List<ActivityEvent> newEventsToInsert = new List<ActivityEvent>();
            TimeSpan totalInterpolationDuration = interpolationEndTime - interpolationStartTime;
            double totalSeconds = totalInterpolationDuration.TotalSeconds;

            // Distribute time evenly. If only 1 recorded event, it gets the middle.
            // If N recorded events, there are N+1 segments.
            for (int i = 0; i < recordedActivities.Count; i++)
            {
                double step = totalSeconds / (recordedActivities.Count + 1);
                DateTime newTimestamp = interpolationStartTime.AddSeconds(step * (i + 1));

                newEventsToInsert.Add(new ActivityEvent
                {
                    Timestamp = newTimestamp,
                    SensorID = recordedActivities[i].SensorID,
                    SensorValue = recordedActivities[i].SensorValue,
                    GroundTruthLabel = recordedActivities[i].GroundTruthLabel,
                    PredictionLabel = recordedActivities[i].GroundTruthLabel // For recorded, prediction is ground truth
                });
                Debug.Log($"[SaveFinalLog] Generated new event: {newTimestamp}, {recordedActivities[i].SensorID}, {recordedActivities[i].SensorValue}, {recordedActivities[i].GroundTruthLabel}");
            }

            // Create a new list for the combined log to avoid modifying _fullActivityLog directly until ready
            List<ActivityEvent> combinedLog = new List<ActivityEvent>(_fullActivityLog);

            // Insert new events into the combined log at the determined actual index
            combinedLog.InsertRange(actualInsertionIndexInFullLog, newEventsToInsert);
            Debug.Log($"[SaveFinalLog] Inserted {newEventsToInsert.Count} new events into combined log at index {actualInsertionIndexInFullLog}. Total combined log size: {combinedLog.Count}");


            // Define the output file path
            string outputFileName = "activity_log_final.csv";
            string outputPath = Path.Combine(Application.streamingAssetsPath, outputFileName);

            try
            {
                using (StreamWriter writer = new StreamWriter(outputPath))
                {
                    // Write header - REMOVED "prediction_label" column
                    writer.WriteLine("timestamp,sensor,sensor_value,ground_truth_label");

                    // Write all events
                    foreach (var ev in combinedLog)
                    {
                        string timestampString = ev.Timestamp.ToString("yyyy/MM/dd HH:mm:ss", CultureInfo.InvariantCulture);
                        // Write only the specified columns
                        writer.WriteLine($"{timestampString},{ev.SensorID},{ev.SensorValue},{ev.GroundTruthLabel}");
                    }
                }
                Debug.Log($"[ActivitySequenceManager] Successfully saved updated activity log to: {outputPath}");
            }
            catch (Exception e)
            {
                Debug.LogError($"[ActivitySequenceManager] Failed to save file at {outputPath}: {e.Message}");
            }
        }
    }
}
