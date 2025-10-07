// AgentController.cs

using System;
using System.Collections.Generic;
using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace StarterAssets
{
    public class AgentController : MonoBehaviour
    {
        [Header("Agent Components")]
        public NavMeshAgent navMeshAgent;
        public ThirdPersonController thirdPersonController;
        public Animator animator;
        public CharacterController characterController;
        public ActivitySequenceManager activitySequenceManager;

        [Header("Mode Management")]
        public Key toggleModeInputKey = Key.T;
        public TextMeshProUGUI modeTextUI;
        public TextMeshProUGUI destinationSensor;

        [Header("Auto Mode Settings")]
        public float autoModeAgentSpeed = 3.0f;
        public float arrivalThreshold = 0.5f;
        [Tooltip("Minimum squared magnitude of agent velocity to consider it stopped at destination.")]
        public float minStoppedVelocitySqrMagnitude = 0.05f;

        public Dictionary<string, Vector3> sensorCoordinates = new Dictionary<string, Vector3>();
        public bool autoModeActive = false;
        private int currentVisitTargetIndex = 0;
        private List<string> internalVisitOrder = new List<string>();

        private bool hasArrivedAtDestination = false;

        private const string ANIMATOR_SPEED_PARAM = "Speed";
        private const string ANIMATOR_MOTIONSPEED_PARAM = "MotionSpeed";

        private GameObject _currentHighlightedSensorGameObject = null;
        private Material _currentHighlightedSensorOriginalMaterial = null;
        private Color _originalEmissionColor = Color.black;

        [Header("Sensor Visual Highlight")]
        public Color sensorHighlightGlowColor = new Color(1f, 1f, 0f, 1f);
        public float highlightIntensity = 1.5f;

        private Dictionary<string, GameObject> _sensorGameObjects = new Dictionary<string, GameObject>();

        [Header("Play/Pause Control")]
        public bool playModeActive = false;
        public bool isPaused = false;

        // Store the index in the processed sequence where the pause occurred
        private int _pauseInsertionIndex = -1;
        // List to store manually recorded activities
        private List<ManualActivityEvent> _recordedManualActivities = new List<ManualActivityEvent>();


        [Header("Progress Slider")]
        public Slider progressSlider;
        private bool isDraggingSlider = false;
        private bool _ignoreSliderValueChange = false;


        // Manual Mode Sensor Detection
        [Header("Manual Mode Sensor Detection")]
        [Tooltip("The distance threshold to consider a sensor 'hit' in manual mode.")]
        public float manualSensorProximityThreshold = 1.5f;
        private string _lastPrintedSensorID = null;


        // UI Elements for Manual Mode Recording
        [Header("Manual Recording UI")]
        public Toggle recordActivityToggle;
        public TMP_Dropdown activityDropdown;
        private string _selectedActivityClass = "Other";


        void Awake()
        {
            if (navMeshAgent == null) navMeshAgent = GetComponent<NavMeshAgent>();
            if (thirdPersonController == null) thirdPersonController = GetComponent<ThirdPersonController>();
            if (animator == null) animator = GetComponent<Animator>();
            if (characterController == null) characterController = GetComponent<CharacterController>();

            if (navMeshAgent == null) Debug.LogError("[AgentController] NavMeshAgent component not found on Awake!");
            if (thirdPersonController == null) Debug.LogError("[AgentController] ThirdPersonController component not found on Awake!");
            if (animator == null) Debug.LogError("[AgentController] Animator component not found on Awake!");
            if (characterController == null) Debug.LogError("[AgentController] CharacterController component not found on Awake!");
        }

        void Start()
        {
            if (activitySequenceManager != null)
            {
                activitySequenceManager.LoadData(this);
            }
            else
            {
                Debug.LogError("[AgentController] ActivitySequenceManager reference not set! Cannot initialize simulation data.");
                enabled = false;
                return;
            }

            InitializeSensorGameObjects();

            autoModeActive = false;
            playModeActive = false;
            isPaused = false;

            if (modeTextUI != null)
            {
                modeTextUI.text = $"Mode: Manual";
            }

            if (thirdPersonController != null) thirdPersonController.canControl = true;
            if (characterController != null) characterController.enabled = true;

            if (navMeshAgent != null)
            {
                if (navMeshAgent.enabled)
                {
                    navMeshAgent.isStopped = true;
                }
                navMeshAgent.enabled = false;
            }
            if (animator != null)
            {
                animator.SetFloat(ANIMATOR_SPEED_PARAM, 0f);
                animator.SetFloat(ANIMATOR_MOTIONSPEED_PARAM, 1f);
            }
            activitySequenceManager.actualActivityText.text = $"Actual Activity: N/A";
            activitySequenceManager.predictedActivityText.text = $"Predicted Activity: N/A";
            destinationSensor.text = $"Heading to: N/A";

            ClearSensorHighlight();

            Debug.Log("[AgentController] Start: Initializing in Manual Mode. CharacterController ENABLED, NavMeshAgent DISABLED.");

            if (progressSlider != null)
            {
                progressSlider.wholeNumbers = true;
                progressSlider.minValue = 0;
                progressSlider.value = 0;
                progressSlider.onValueChanged.AddListener(OnSliderValueChange);
                progressSlider.interactable = false;
            }

            if (recordActivityToggle != null)
            {
                recordActivityToggle.gameObject.SetActive(true);
                recordActivityToggle.isOn = false;
                recordActivityToggle.onValueChanged.AddListener(OnRecordToggleChanged);
            }
            if (activityDropdown != null)
            {
                PopulateActivityDropdown();
                activityDropdown.gameObject.SetActive(false);
                activityDropdown.onValueChanged.AddListener(OnActivityDropdownChanged);
            }
        }

        void Update()
        {
            if (playModeActive && Keyboard.current[toggleModeInputKey].wasPressedThisFrame)
            {
                ToggleMode(!autoModeActive);
            }

            if (autoModeActive && !isPaused && navMeshAgent != null && animator != null)
            {
                float currentPhysicalSpeed = navMeshAgent.velocity.magnitude;
                const float ANIMATOR_BASE_WALK_SPEED_THRESHOLD = 2.0f;
                float animationSpeed = 0f;
                if (autoModeAgentSpeed > 0)
                {
                    animationSpeed = (currentPhysicalSpeed / autoModeAgentSpeed) * ANIMATOR_BASE_WALK_SPEED_THRESHOLD;
                }

                animator.SetFloat(ANIMATOR_SPEED_PARAM, animationSpeed, 0.1f, Time.deltaTime);
                animator.SetFloat(ANIMATOR_MOTIONSPEED_PARAM, 1f);

                if (!navMeshAgent.pathPending &&
                    navMeshAgent.remainingDistance <= navMeshAgent.stoppingDistance &&
                    navMeshAgent.velocity.sqrMagnitude < minStoppedVelocitySqrMagnitude &&
                    !hasArrivedAtDestination)
                {
                    hasArrivedAtDestination = true;
                    Debug.Log($"Agent truly arrived at sensor {currentVisitTargetIndex}. Setting next destination.");
                    currentVisitTargetIndex++;
                    SetNextDestination();
                }

                if (progressSlider != null && !isDraggingSlider)
                {
                    _ignoreSliderValueChange = true;
                    UpdateSliderProgress();
                    _ignoreSliderValueChange = false;
                }
            }
            else if (!autoModeActive) // Only check for sensor proximity in manual mode
            {
                CheckForSensorProximity();
            }
        }

        // Checks if the agent is near a sensor in manual mode and prints a message only on entry.
        private void CheckForSensorProximity()
        {
            if (recordActivityToggle != null && recordActivityToggle.isOn)
            {
                string currentDetectedSensorID = null;

                Vector3 agentPosition = transform.position;
                foreach (var kvp in sensorCoordinates)
                {
                    string sensorID = kvp.Key;
                    Vector3 sensorPosition = kvp.Value;

                    Vector3 agentPositionFlat = new Vector3(agentPosition.x, 0, agentPosition.z);
                    Vector3 sensorPositionFlat = new Vector3(sensorPosition.x, 0, sensorPosition.z);

                    if (Vector3.Distance(agentPositionFlat, sensorPositionFlat) <= manualSensorProximityThreshold)
                    {
                        currentDetectedSensorID = sensorID; // Agent is over this sensor
                        break; // Found one, no need to check others in this frame for this logic
                    }
                }

                // --- Handle Activation (Entering a sensor's proximity) ---
                if (currentDetectedSensorID != null && currentDetectedSensorID != _lastPrintedSensorID)
                {
                    char sensorType = currentDetectedSensorID[0]; // Get the first character to determine sensor type
                    string sensorValue = "";

                    if (sensorType == 'M') // Motion sensor
                    {
                        sensorValue = "ON";
                        Debug.Log($"[Manual Mode] Agent entered Motion Sensor: {currentDetectedSensorID} - Activity: {_selectedActivityClass} - Value: {sensorValue}");
                        RecordManualEvent(currentDetectedSensorID, sensorValue, _selectedActivityClass);
                    }
                    else if (sensorType == 'D') // Door sensor
                    {
                        sensorValue = "OPEN";
                        Debug.Log($"[Manual Mode] Agent entered Door Sensor: {currentDetectedSensorID} - Activity: {_selectedActivityClass} - Value: {sensorValue}");
                        RecordManualEvent(currentDetectedSensorID, sensorValue, _selectedActivityClass);
                    }
                    else if (sensorType == 'T') // Temperature sensor - ignore activation
                    {
                        Debug.Log($"[Manual Mode] Ignoring activation for Temperature Sensor: {currentDetectedSensorID}");
                        // We still update _lastPrintedSensorID so that deactivation can be handled if necessary
                        // (though for 'T' it will also be ignored). This prevents repeated "ignoring" logs.
                    }

                    _lastPrintedSensorID = currentDetectedSensorID; // Update the last active sensor ID
                }
                // --- Handle Deactivation (Leaving a sensor's proximity) ---
                else if (currentDetectedSensorID == null && _lastPrintedSensorID != null)
                {
                    // Agent has left the last detected sensor area
                    char lastSensorType = _lastPrintedSensorID[0];
                    string sensorValue = "";

                    if (lastSensorType == 'M') // Motion sensor
                    {
                        sensorValue = "OFF";
                        Debug.Log($"[Manual Mode] Agent left Motion Sensor: {_lastPrintedSensorID} - Activity: {_selectedActivityClass} - Value: {sensorValue}");
                        RecordManualEvent(_lastPrintedSensorID, sensorValue, _selectedActivityClass);
                    }
                    else if (lastSensorType == 'D') // Door sensor
                    {
                        sensorValue = "CLOSE";
                        Debug.Log($"[Manual Mode] Agent left Door Sensor: {_lastPrintedSensorID} - Activity: {_selectedActivityClass} - Value: {sensorValue}");
                        RecordManualEvent(_lastPrintedSensorID, sensorValue, _selectedActivityClass);
                    }
                    else if (lastSensorType == 'T') // Temperature sensor - ignore deactivation
                    {
                        Debug.Log($"[Manual Mode] Ignoring deactivation for Temperature Sensor: {_lastPrintedSensorID}");
                    }

                    _lastPrintedSensorID = null; // Reset to allow new sensor detection
                }
            }
            else // If recording is off, ensure the last printed sensor ID is reset
            {
                if (_lastPrintedSensorID != null)
                {
                    _lastPrintedSensorID = null;
                }
            }
        }

        private void RecordManualEvent(string sensorID, string sensorValue, string activityLabel)
        {
            // Create a new manual event and add it to the list
            _recordedManualActivities.Add(new ManualActivityEvent(sensorID, sensorValue, activityLabel));
            Debug.Log($"[Manual Recording] Recorded activity: Sensor={sensorID}, Value={sensorValue}, Activity={activityLabel}. Total recorded: {_recordedManualActivities.Count}");
        }

        // This method is called automatically when the application quits or stops playing in editor
        void OnApplicationQuit()
        {
            Debug.Log("[AgentController] OnApplicationQuit called. Attempting to save recorded activities.");
            if (activitySequenceManager != null)
            {
                // Pass the recorded activities and the index where the pause occurred
                // This index tells the ActivitySequenceManager where to insert the new data
                activitySequenceManager.SaveFinalLog(_recordedManualActivities, _pauseInsertionIndex);
            }
            else
            {
                Debug.LogError("[AgentController] Cannot save: ActivitySequenceManager reference is null on application quit.");
            }
        }

        private void PopulateActivityDropdown()
        {
            if (activityDropdown == null || activitySequenceManager == null || activitySequenceManager.ActivityClasses == null)
            {
                Debug.LogWarning("[AgentController] Cannot populate activity dropdown: references missing or ActivityClasses list is null.");
                return;
            }

            activityDropdown.ClearOptions();
            List<string> options = activitySequenceManager.ActivityClasses;

            if (options.Count == 0)
            {
                options.Add("Other");
                Debug.LogWarning("[AgentController] No activity classes loaded, defaulting to 'Other'.");
            }

            activityDropdown.AddOptions(options);

            int otherIndex = options.IndexOf("Other");
            if (otherIndex != -1)
            {
                activityDropdown.value = otherIndex;
            }
            else if (options.Count > 0)
            {
                activityDropdown.value = 0;
            }

            if (activityDropdown.options.Count > 0)
            {
                _selectedActivityClass = activityDropdown.options[activityDropdown.value].text;
                Debug.Log($"[AgentController] Initial activity class set to: {_selectedActivityClass}");
            }
            else
            {
                _selectedActivityClass = "N/A";
                activityDropdown.interactable = false;
                Debug.LogError("[AgentController] Activity dropdown has no options to select from after population!");
            }
        }

        public void OnRecordToggleChanged(bool isOn)
        {
            if (activityDropdown != null)
            {
                activityDropdown.gameObject.SetActive(isOn);
            }
            if (!isOn)
            {
                if (activityDropdown != null)
                {
                    int otherIndex = activityDropdown.options.IndexOf(activityDropdown.options.Find(option => option.text == "Other"));
                    if (otherIndex != -1)
                    {
                        activityDropdown.value = otherIndex;
                    }
                    else
                    {
                        activityDropdown.value = 0;
                    }
                }
                _selectedActivityClass = "Other";
                Debug.Log("[Manual Mode] Recording off. Activity class reset to 'Other'.");
            }
            else
            {
                if (activityDropdown != null && activityDropdown.options.Count > 0)
                {
                    _selectedActivityClass = activityDropdown.options[activityDropdown.value].text;
                }
            }
        }

        public void OnActivityDropdownChanged(int index)
        {
            if (activityDropdown != null && index >= 0 && index < activityDropdown.options.Count)
            {
                _selectedActivityClass = activityDropdown.options[index].text;
                Debug.Log($"[Manual Mode] Activity class set to: {_selectedActivityClass}");
            }
        }

        public void OnSliderValueChange(float sliderValue)
        {
            if (_ignoreSliderValueChange)
            {
                return;
            }

            int newIndex = Mathf.RoundToInt(sliderValue);

            if (newIndex != currentVisitTargetIndex && newIndex >= 0 && newIndex < internalVisitOrder.Count)
            {
                isDraggingSlider = true;
                currentVisitTargetIndex = newIndex;

                if (navMeshAgent != null && navMeshAgent.enabled && navMeshAgent.isOnNavMesh)
                {
                    navMeshAgent.isStopped = true;
                    Debug.Log("[AgentController] NavMeshAgent stopped due to slider interaction.");
                }
                else
                {
                    Debug.Log("[AgentController] NavMeshAgent not active or on NavMesh, skipping stop command during slider interaction.");
                }

                if (sensorCoordinates.TryGetValue(internalVisitOrder[currentVisitTargetIndex], out Vector3 newPosition))
                {
                    if (characterController != null) characterController.enabled = false;
                    transform.position = newPosition;
                    if (characterController != null) characterController.enabled = true;
                    Debug.Log($"[AgentController] Player position warped to new slider location: {newPosition}");

                    if (autoModeActive)
                    {
                        SetNextDestination();
                    }
                    else
                    {
                        ClearSensorHighlight();
                        HighlightSensor(internalVisitOrder[currentVisitTargetIndex]);
                        destinationSensor.text = $"Heading to: N/A";
                    }
                }
                else
                {
                    Debug.LogWarning($"[AgentController] Sensor ID '{internalVisitOrder[currentVisitTargetIndex]}' not found for slider warp.");
                }
            }

            if (!Input.GetMouseButton(0))
            {
                isDraggingSlider = false;
            }
        }

        private void UpdateSliderProgress()
        {
            if (internalVisitOrder.Count > 0 && currentVisitTargetIndex < internalVisitOrder.Count)
            {
                float targetSliderValue = currentVisitTargetIndex;
                if (autoModeActive && navMeshAgent != null && navMeshAgent.enabled && navMeshAgent.hasPath && !navMeshAgent.isStopped)
                {
                    if (currentVisitTargetIndex < internalVisitOrder.Count)
                    {
                        Vector3 currentAgentPosition = transform.position;
                        Vector3 nextDestination = navMeshAgent.destination;
                        Vector3 previousDestination = currentVisitTargetIndex > 0 ?
                                                     sensorCoordinates[internalVisitOrder[currentVisitTargetIndex - 1]] :
                                                     currentAgentPosition;
                        float segmentLength = Vector3.Distance(previousDestination, nextDestination);
                        float distanceAlongSegment = segmentLength > 0 ? Vector3.Distance(previousDestination, currentAgentPosition) / segmentLength : 0;

                        distanceAlongSegment = Mathf.Clamp01(distanceAlongSegment);
                        targetSliderValue = currentVisitTargetIndex - (currentVisitTargetIndex > 0 ? 1 : 0) + distanceAlongSegment;
                    }
                }

                if (!isDraggingSlider)
                {
                    progressSlider.value = Mathf.Lerp(progressSlider.value, targetSliderValue, Time.deltaTime * 5f);
                }
            }
            else if (progressSlider != null && internalVisitOrder.Count > 0)
            {
                if (currentVisitTargetIndex >= internalVisitOrder.Count)
                {
                    if (!isDraggingSlider) progressSlider.value = progressSlider.maxValue;
                }
            }
        }

        public void PlaySimulation()
        {
            if (!playModeActive)
            {
                Debug.Log("[AgentController] Play Simulation button pressed.");
                playModeActive = true;
                isPaused = false;
                ToggleMode(true);
            }
            else if (isPaused)
            {
                Debug.Log("[AgentController] Resuming Simulation.");
                isPaused = false;
                ToggleMode(true); // This will re-enable auto mode and continue
            }
        }

        public void PauseSimulation()
        {
            if (playModeActive && autoModeActive && !isPaused)
            {
                Debug.Log("[AgentController] Pause Simulation button pressed.");
                isPaused = true;
                // Capture the current index in the processed order as the insertion point for recorded data
                _pauseInsertionIndex = currentVisitTargetIndex;
                Debug.Log($"[AgentController] Simulation paused at index: {_pauseInsertionIndex}");
                ToggleMode(false); // This will switch to manual mode
            }
        }

        private void InitializeSensorGameObjects()
        {
            _sensorGameObjects.Clear();
            Debug.Log("[AgentController] Initializing sensor GameObjects for highlighting.");

            foreach (string sensorID in sensorCoordinates.Keys)
            {
                GameObject sensorObj = GameObject.Find(sensorID);
                if (sensorObj != null)
                {
                    _sensorGameObjects[sensorID] = sensorObj;
                    Renderer renderer = sensorObj.GetComponent<Renderer>();
                    if (renderer != null && renderer.material != null)
                    {
                    }
                }
                else
                {
                    Debug.LogWarning($"[AgentController] Sensor GameObject with ID '{sensorID}' not found in scene. Cannot highlight it.");
                }
            }
            Debug.Log($"[AgentController] Found and mapped {_sensorGameObjects.Count} sensor GameObjects.");
        }


        public void SetVisitOrderAndReset(List<string> newVisitOrder)
        {
            internalVisitOrder = newVisitOrder;
            currentVisitTargetIndex = 0;
            Debug.Log($"[AgentController] SetVisitOrderAndReset called. Internal visit order set with {internalVisitOrder.Count} entries.");

            if (progressSlider != null)
            {
                _ignoreSliderValueChange = true;
                progressSlider.maxValue = Mathf.Max(0, internalVisitOrder.Count - 1);
                progressSlider.value = 0;
                _ignoreSliderValueChange = false;
            }
            hasArrivedAtDestination = false;

            if (autoModeActive && internalVisitOrder.Count > 0)
            {
                SetNextDestination(currentVisitTargetIndex);
            }
        }

        public void SetNextDestination(int? index = null)
        {
            if (index.HasValue)
            {
                currentVisitTargetIndex = index.Value;
            }

            hasArrivedAtDestination = false;

            if (navMeshAgent == null || !navMeshAgent.enabled || !navMeshAgent.isOnNavMesh)
            {
                Debug.LogWarning("[AgentController] Cannot set destination: NavMeshAgent is not active or not on NavMesh.");
                if (animator != null)
                {
                    animator.SetFloat(ANIMATOR_SPEED_PARAM, 0f);
                    animator.SetFloat(ANIMATOR_MOTIONSPEED_PARAM, 1f);
                }
                ClearSensorHighlight();
                activitySequenceManager.actualActivityText.text = $"Actual Activity: N/A";
                activitySequenceManager.predictedActivityText.text = $"Predicted Activity: N/A";
                return;
            }

            if (currentVisitTargetIndex >= internalVisitOrder.Count)
            {
                Debug.Log("Agent completed entire log sequence. Stopping.");
                if (navMeshAgent != null)
                {
                    navMeshAgent.isStopped = true;
                    if (animator != null)
                    {
                        animator.SetFloat(ANIMATOR_SPEED_PARAM, 0f);
                        animator.SetFloat(ANIMATOR_MOTIONSPEED_PARAM, 1f);
                    }
                }
                ClearSensorHighlight();
                if (destinationSensor != null)
                {
                    destinationSensor.text = $"Heading to: N/A";
                }
                if (progressSlider != null)
                {
                    _ignoreSliderValueChange = true;
                    progressSlider.value = progressSlider.maxValue;
                    _ignoreSliderValueChange = false;
                }
                activitySequenceManager.actualActivityText.text = $"Actual Activity: N/A";
                activitySequenceManager.predictedActivityText.text = $"Predicted Activity: N/A";
                return;
            }

            string targetSensorID = internalVisitOrder[currentVisitTargetIndex];
            if (sensorCoordinates.TryGetValue(targetSensorID, out Vector3 targetPosition))
            {
                navMeshAgent.SetDestination(targetPosition);
                navMeshAgent.isStopped = false;
                Debug.Log($"[SetDestination] Successfully set destination to: '{targetSensorID}' at {targetPosition}");
                HighlightSensor(targetSensorID);

                if (destinationSensor != null)
                {
                    destinationSensor.text = $"Heading to: <color=#FFFF00>{targetSensorID}</color>";
                }

                activitySequenceManager.SetCurrentVisitIndex(currentVisitTargetIndex);
            }
            else
            {
                Debug.LogError($"Sensor ID '{targetSensorID}' not found in sensor coordinates mapping. Skipping to next target.");
                currentVisitTargetIndex++;
                SetNextDestination();
            }
        }

        private void HighlightSensor(string sensorIDToHighlight)
        {
            ClearSensorHighlight();

            if (_sensorGameObjects.TryGetValue(sensorIDToHighlight, out GameObject sensorObj))
            {
                Renderer renderer = sensorObj.GetComponent<Renderer>();
                if (renderer != null && renderer.material != null)
                {
                    renderer.material.EnableKeyword("_EMISSION");
                    renderer.material.SetColor("_EmissionColor", sensorHighlightGlowColor * highlightIntensity);

                    _currentHighlightedSensorGameObject = sensorObj;
                }
                else
                {
                    Debug.LogWarning($"[AgentController] Sensor GameObject '{sensorIDToHighlight}' found but has no Renderer or Material. Cannot highlight.");
                }
            }
            else
            {
                Debug.LogWarning($"[AgentController] Sensor GameObject '{sensorIDToHighlight}' not found in scene for highlighting.");
            }
        }

        private void ClearSensorHighlight()
        {
            if (_currentHighlightedSensorGameObject != null)
            {
                Renderer renderer = _currentHighlightedSensorGameObject.GetComponent<Renderer>();
                if (renderer != null && renderer.material != null)
                {
                    renderer.material.SetColor("_EmissionColor", Color.black);
                }
                _currentHighlightedSensorGameObject = null;
            }
        }

        public void ToggleMode(bool newAutoModeState)
        {
            if (newAutoModeState && !playModeActive)
            {
                Debug.LogWarning("[AgentController] Cannot enter Auto Mode. 'Play' button must be pressed first.");
                return;
            }

            autoModeActive = newAutoModeState;
            Debug.Log($"Switching to {(autoModeActive ? "Auto Mode" : "Manual Mode")}");

            if (characterController == null)
            {
                characterController = GetComponent<CharacterController>();
                if (characterController == null)
                {
                    Debug.LogError("[AgentController] CharacterController not found during ToggleMode!");
                    return;
                }
            }

            if (autoModeActive)
            {
                isPaused = false;
                if (thirdPersonController != null)
                {
                    thirdPersonController.canControl = false;
                    thirdPersonController.ResetVerticalVelocity();
                }
                if (characterController != null) characterController.enabled = false;
                Debug.Log("[AgentController] CharacterController DISABLED for Auto Mode via Toggle.");

                if (navMeshAgent != null)
                {
                    navMeshAgent.enabled = true;
                    navMeshAgent.isStopped = false;
                    navMeshAgent.speed = autoModeAgentSpeed;
                }
                Debug.Log("[AgentController] NavMeshAgent ENABLED for Auto Mode via Toggle.");

                if (internalVisitOrder.Count > 0 && sensorCoordinates.Count > 0)
                {
                    SetNextDestination(currentVisitTargetIndex);
                }
                else
                {
                    Debug.LogWarning("[AgentController] No visit order or coordinates available when entering auto mode. Agent will not move.");
                    if (animator != null) animator.SetFloat(ANIMATOR_SPEED_PARAM, 0f);
                    ClearSensorHighlight();
                    if (destinationSensor != null) destinationSensor.text = $"Heading to: N/A";
                    activitySequenceManager.actualActivityText.text = $"Actual Activity: N/A";
                    activitySequenceManager.predictedActivityText.text = $"Predicted Activity: N/A";
                }
                string colorCode = activitySequenceManager.colorCode;
                if (string.Equals(activitySequenceManager.actualActivityLabel, activitySequenceManager.predictedActivityLabel, StringComparison.OrdinalIgnoreCase))
                {
                    colorCode = "#00FF00";
                }
                else
                {
                    colorCode = "#FF0000";
                }
                activitySequenceManager.actualActivityText.text = $"<color={colorCode}>Actual Activity: <b>{activitySequenceManager.actualActivityLabel}</b></color>";
                activitySequenceManager.predictedActivityText.text = $"<color={colorCode}>Predicted Activity: <b>{activitySequenceManager.predictedActivityLabel}</b></color>";

                if (progressSlider != null)
                {
                    progressSlider.interactable = true;
                }

                if (recordActivityToggle != null) recordActivityToggle.gameObject.SetActive(false);
                if (activityDropdown != null) activityDropdown.gameObject.SetActive(false);
            }
            else
            {
                if (thirdPersonController != null)
                {
                    thirdPersonController.canControl = true;
                    thirdPersonController.ResetVerticalVelocity();
                }
                if (characterController != null) characterController.enabled = true;
                Debug.Log("[AgentController] CharacterController ENABLED for Manual Mode via Toggle.");

                if (navMeshAgent != null)
                {
                    navMeshAgent.isStopped = true;
                    navMeshAgent.enabled = false;
                }
                Debug.Log("[AgentController] NavMeshAgent DISABLED for Manual Mode via Toggle.");

                activitySequenceManager.actualActivityText.text = $"Actual Activity: N/A";
                activitySequenceManager.predictedActivityText.text = $"Predicted Activity: N/A";
                ClearSensorHighlight();
                destinationSensor.text = $"Heading to: N/A";

                if (progressSlider != null)
                {
                    progressSlider.interactable = false;
                }

                if (recordActivityToggle != null) recordActivityToggle.gameObject.SetActive(true);
            }

            if (modeTextUI != null)
            {
                modeTextUI.text = $"Mode: {(autoModeActive ? "Auto" : "Manual")}";
            }
        }
    }
}