using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using VRC.SDKBase;

namespace AwAVR.PresetCreator
{
    class Preset
    {
        public VRC_AvatarParameterDriver.Parameter Parameter { get; set; }
        public bool Change { get; set; } // If the parameter should change in the preset
        public bool Modified { get; set; } // If the parameter has changed options that are not yet applied

        public Preset(VRC_AvatarParameterDriver.Parameter parameter, bool change)
        {
            Parameter = parameter;
            Change = change;
            Modified = false;
        }
    }

    public class PresetCreator : EditorWindow
    {
        private sealed class PresetSelectionEntry
        {
            public string Name;
            public bool IsSaveable;
            public AnimatorState DefinedState;
        }

        #region Variables

        private static string _windowTitle = "Preset Creator";
        private List<VRCAvatarDescriptor> _avatars = null;
        private VRCAvatarDescriptor _avatar = null;
        private VRCExpressionParameters _vrcParams = null;
        private AnimatorController _fx = null;
        private AnimatorControllerLayer _presetsLayer = null;
        private AnimatorState _currentPreset = null;
        private ChildAnimatorState[] _presets = { };
        private List<Preset> _presetsParameters = new List<Preset>();
        private string _newPresetName = "";
        private string _newSaveablePresetName = "";
        private bool _addNewPreset = false;
        private bool _newPresetIsSaveable = false;
        private bool _renamePreset = false;
        private bool _writeDefaults = true;
        private const float ParameterTypeColumnWidth = 70f;
        private Vector2 _scrollPos = Vector2.zero;
        private Vector2 _foundScrollPos = Vector2.zero;
        private Vector2 _unconfiguredToggleScrollPos = Vector2.zero;
        private float _presetListHeight = 180f;
        private float _unconfiguredToggleListHeight = 100f;
        private int _selectedPresetIndex = 0;
        private bool _selectedIsSaveablePreset;
        private string _selectedSaveablePresetName = "";
        private readonly HashSet<string> _selectedParametersToAdd = new HashSet<string>();
        private readonly HashSet<string> _saveablePresetParameters = new HashSet<string>();
        private readonly HashSet<string> _loadedSaveablePresetParameters = new HashSet<string>();
        private static GUIStyle _listTitleStyle;

        #endregion

        #region Window

        [MenuItem("Tools/AwA/Preset Creator", false, -100)]
        public static void ShowWindow()
        {
            var window = GetWindow<PresetCreator>(_windowTitle);
            window.titleContent = new GUIContent(
                image: EditorGUIUtility.IconContent("d_Audio Mixer@2x").image,
                text: _windowTitle,
                tooltip: "Create preset for a VRChat avatar"
            );
            window.minSize = new Vector2(450f, window.minSize.y);
        }

        public void OnEnable()
        {
            _avatars = Core.GetAvatarsInScene();

            if (_avatars.Count == 0)
            {
                EditorGUILayout.HelpBox("Please place an avatar in the scene", MessageType.Error);
                _avatars = null;
                return;
            }

            if (_avatars.Count == 1)
            {
                _avatar = _avatars.First();
                _avatars.Clear();
                return;
            }

        }

        public void OnGUI()
        {
            Core.Title(_windowTitle);

            // Avatar
            Core.GetAvatar(ref _avatar, ref _avatars);
            if (!_avatar)
            {
                EditorGUILayout.HelpBox("Please select an avatar", MessageType.Error);
                return;
            }

            // Get avatar parameters
            if (_avatar.expressionParameters)
                _vrcParams = _avatar.expressionParameters;
            else
                return;

            // Get FX Animator
            _fx = Core.GetAnimatorController(_avatar);

            if (_fx == null)
            {
                EditorGUILayout.HelpBox("Can't find an FX animator on your avatar. Please add one", MessageType.Error);
                return;
            }

            // Presets layer
            _presetsLayer = Core.GetLayerByName(_fx, "Presets");
            if (_presetsLayer == null)
            {
                ShowWriteDefaultsToggle();
                AskAddPresetsLayer();
                return;
            }

            // Get presets
            _presets = _presetsLayer.stateMachine.states;
            var hasPresets = _presets.Length > 1 || CustomSavePresetAnimator.GetPresetNames(_fx).Count > 0;
            if (!hasPresets)
                EditorGUILayout.HelpBox("No presets found.", MessageType.Info);
            else
                PresetSelection();

            // New preset
            if (_addNewPreset)
            {
                AddPreset();
                return;
            }

            // New/Update preset buttons
            ShowEditButtons();

            if (_selectedIsSaveablePreset)
            {
                DrawSaveablePresetParameterSelection();
                if (_renamePreset)
                {
                    ShowSaveablePresetRenameGUI();
                    return;
                }
                DrawSaveablePresets();
                return;
            }

            // Rename Preset Shiz
            if (_renamePreset)
            {
                ShowRenameGUI();
                return;
            }

            // List params
            if (_currentPreset)
            {
                ListParams();
            }
        }

        #endregion

        #region GUIHelpers

        private void ShowWriteDefaultsToggle()
        {
            var content = new GUIContent("Write Defaults",
                tooltip: "This just exists to shut up the VRChat SDK and VRCFury.");
            _writeDefaults = GUILayout.Toggle(_writeDefaults, content, GUILayout.Width(100));
        }

        private void PresetSelection()
        {
            var entries = new List<PresetSelectionEntry>();
            foreach (var child in _presets)
            {
                if (child.state == null || child.state.name == "Idle")
                    continue;

                entries.Add(new PresetSelectionEntry
                {
                    Name = child.state.name,
                    DefinedState = child.state
                });
            }
            entries.AddRange(CustomSavePresetAnimator.GetPresetNames(_fx).Select(name =>
                new PresetSelectionEntry { Name = name, IsSaveable = true }));
            if (entries.Count == 0)
                return;

            var selectedIndex = entries.FindIndex(entry =>
                _selectedIsSaveablePreset
                    ? entry.IsSaveable && entry.Name == _selectedSaveablePresetName
                    : !entry.IsSaveable && entry.DefinedState == _currentPreset);
            if (selectedIndex < 0)
            {
                selectedIndex = 0;
                SelectPresetEntry(entries[selectedIndex]);
            }

            using (new GUILayout.HorizontalScope())
            {
                var options = entries.Select(entry =>
                    entry.IsSaveable ? $"Saveable: {entry.Name}" : $"Defined: {entry.Name}").ToArray();
                var newSelectedIndex = EditorGUILayout.Popup("Preset", selectedIndex, options);
                if (newSelectedIndex != selectedIndex)
                {
                    if (HasUnsavedPresetChanges() &&
                        !EditorUtility.DisplayDialog("Unsaved Changes",
                            "You have unsaved changes in the current preset. Do you want to continue without saving?",
                            "Discard Changes", "Cancel"))
                    {
                        newSelectedIndex = selectedIndex;
                        Repaint();
                    }
                    else
                        SelectPresetEntry(entries[newSelectedIndex]);
                }

                if (!_selectedIsSaveablePreset)
                    ShowWriteDefaultsToggle();
            }
        }

        private bool HasUnsavedPresetChanges()
        {
            return _selectedIsSaveablePreset
                ? !_saveablePresetParameters.SetEquals(_loadedSaveablePresetParameters)
                : _presetsParameters.Any(parameter => parameter.Modified);
        }

        private void SelectPresetEntry(PresetSelectionEntry entry)
        {
            if (entry.IsSaveable)
            {
                _selectedIsSaveablePreset = true;
                _selectedSaveablePresetName = entry.Name;
                LoadSaveablePresetParameters(entry.Name);
                return;
            }

            _selectedIsSaveablePreset = false;
            _selectedSaveablePresetName = "";
            _selectedPresetIndex = Array.FindIndex(_presets, child => child.state == entry.DefinedState) - 1;
            UpdatePresetsList();
            _loadedSaveablePresetParameters.Clear();
        }

        private void LoadSaveablePresetParameters(string presetName)
        {
            _saveablePresetParameters.Clear();
            _loadedSaveablePresetParameters.Clear();
            foreach (var parameterName in CustomSavePresetAnimator.GetSourceParameterNames(_fx, presetName))
            {
                _saveablePresetParameters.Add(parameterName);
                _loadedSaveablePresetParameters.Add(parameterName);
            }
        }

        private void ShowEditButtons()
        {
            using (new GUILayout.HorizontalScope())
            {
                var style = new GUIStyle(GUI.skin.button);

                if (GUILayout.Button(new GUIContent("New Defined Preset",
                        EditorGUIUtility.IconContent("d_Toolbar Plus").image),
                        style))
                    NewPreset(false);

                if (GUILayout.Button(new GUIContent("New Saveable Preset",
                        EditorGUIUtility.IconContent("d_Toolbar Plus").image),
                        style))
                    NewPreset(true);
            }

            var hasSelectedPreset = _selectedIsSaveablePreset || _currentPreset != null;
            using (new EditorGUI.DisabledGroupScope(!hasSelectedPreset))
            using (new GUILayout.HorizontalScope())
            {
                var style = new GUIStyle(GUI.skin.button);

                if (GUILayout.Button(new GUIContent("Delete Preset",
                        EditorGUIUtility.IconContent("d_Toolbar Minus").image), style))
                    DeletePreset();

                if (GUILayout.Button(new GUIContent("Rename Preset",
                        EditorGUIUtility.IconContent("d_editicon.sml").image), style))
                    RenamePreset();

                if (GUILayout.Button(new GUIContent("Copy Preset",
                        EditorGUIUtility.IconContent("TreeEditor.Duplicate").image), style))
                    ShowCopyParamsMenu();

                if (_selectedIsSaveablePreset)
                {
                    if (GUILayout.Button(new GUIContent("Update Preset",
                            EditorGUIUtility.IconContent("Refresh").image), style))
                        UpdateSaveablePresetParameters();
                }
                else if (GUILayout.Button(new GUIContent("Update Preset",
                             EditorGUIUtility.IconContent("Refresh").image), style))
                {
                    UpdatePreset();
                }
            }
        }

        private void ShowCopyParamsMenu()
        {
            if (_selectedIsSaveablePreset)
            {
                ShowCopyParamsMenuForSaveablePreset();
                return;
            }

            var menu = new GenericMenu();
            foreach (var preset in _presets)
            {
                var sourcePreset = preset.state;
                if (!sourcePreset || sourcePreset.name == "None" || sourcePreset == _currentPreset)
                    continue;

                menu.AddItem(new GUIContent(sourcePreset.name), false, () => CopyParamsFromPreset(sourcePreset));
            }

            menu.ShowAsContext();
        }

        private void ShowCopyParamsMenuForSaveablePreset()
        {
            var menu = new GenericMenu();
            var itemCount = 0;
            foreach (var child in _presets)
            {
                var sourcePreset = child.state;
                if (!sourcePreset || sourcePreset.name == "Idle")
                    continue;

                var sourceDriver = sourcePreset.behaviours.OfType<VRCAvatarParameterDriver>().FirstOrDefault();
                if (sourceDriver == null)
                    continue;

                var sourceNames = sourceDriver.parameters
                    .Where(parameter => !parameter.name.StartsWith("Presets/") &&
                                        !parameter.name.StartsWith("Blend/") &&
                                        !parameter.name.StartsWith("SA/"))
                    .Select(parameter => parameter.name)
                    .Distinct(StringComparer.Ordinal)
                    .ToList();
                if (sourceNames.Count == 0)
                    continue;

                menu.AddItem(new GUIContent($"Defined/{sourcePreset.name}"), false,
                    () => CopyParametersToSaveablePreset(sourceNames, sourcePreset.name));
                itemCount++;
            }

            foreach (var sourceName in CustomSavePresetAnimator.GetPresetNames(_fx))
            {
                if (sourceName == _selectedSaveablePresetName)
                    continue;

                var sourceNames = CustomSavePresetAnimator.GetSourceParameterNames(_fx, sourceName);
                menu.AddItem(new GUIContent($"Saveable/{sourceName}"), false,
                    () => CopyParametersToSaveablePreset(sourceNames, sourceName));
                itemCount++;
            }

            if (itemCount == 0)
                menu.AddDisabledItem(new GUIContent("No other presets"));

            menu.ShowAsContext();
        }

        private void CopyParametersToSaveablePreset(IEnumerable<string> sourceNames, string sourcePresetName)
        {
            var confirmationMessage =
                $"Copying parameters from \"{sourcePresetName}\" will replace the parameters assigned to \"{_selectedSaveablePresetName}\".";
            if (HasUnsavedPresetChanges())
                confirmationMessage += "\n\nUnsaved parameter selections will also be discarded.";

            if (!EditorUtility.DisplayDialog("Overwrite Saveable Preset Parameters", confirmationMessage,
                    "Copy Parameters", "Cancel"))
                return;

            _saveablePresetParameters.Clear();
            _saveablePresetParameters.UnionWith(sourceNames);
            UpdateSaveablePresetParameters();
        }

        private void DrawSaveablePresets()
        {
            DrawListTitle("Custom Save Presets");

            var saveablePresetNames = CustomSavePresetAnimator.GetPresetNames(_fx);
            if (saveablePresetNames.Count == 0)
            {
                EditorGUILayout.HelpBox("No saveable presets have been created yet.", MessageType.Info);
                return;
            }

            EditorGUILayout.HelpBox("Each action button copies its control parameter path for use in an Expressions Menu.",
                MessageType.None);
            foreach (var presetName in saveablePresetNames)
            {
                using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
                {
                    GUILayout.Label(presetName, GUILayout.ExpandWidth(true));
                    DrawSaveablePresetActionButton(presetName, "Save");
                    DrawSaveablePresetActionButton(presetName, "Load");
                    DrawSaveablePresetActionButton(presetName, "Reset");
                }
            }
        }

        private void DrawSaveablePresetParameterSelection()
        {
            var parameters = GetPresetParameters()
                .Where(parameter => !parameter.name.StartsWith("Presets/") &&
                                    !parameter.name.StartsWith("Blend/"))
                .ToList();
            var availableNames = new HashSet<string>(parameters.Select(parameter => parameter.name));
            _saveablePresetParameters.RemoveWhere(parameterName => !availableNames.Contains(parameterName));

            var toggles = GetVRCFuryToggles();
            var togglesByParameter = new Dictionary<string, VRCFuryToggleInfo>();
            foreach (var toggle in toggles)
            {
                var parameterName = GetToggleParameterName(toggle.Model.GetType(), toggle.Model);
                if (!string.IsNullOrWhiteSpace(parameterName) && !togglesByParameter.ContainsKey(parameterName))
                    togglesByParameter.Add(parameterName, toggle);
            }

            var unconfiguredToggles = toggles
                .Where(toggle => string.IsNullOrWhiteSpace(
                    GetToggleParameterName(toggle.Model.GetType(), toggle.Model)))
                .ToList();

            DrawListTitle("Found Parameters");
            DrawFoundParameterListHeader();
            _foundScrollPos = GUILayout.BeginScrollView(_foundScrollPos,
                GUILayout.Height(Mathf.Clamp(position.height * 0.25f, 80f, 180f)));
            var rowIndex = 0;
            foreach (var parameter in parameters)
            {
                var previousBackgroundColor = GUI.backgroundColor;
                GUI.backgroundColor = GetAlternatingParameterRowColor(rowIndex++);
                GUILayout.BeginHorizontal(EditorStyles.helpBox);

                var isSelected = _saveablePresetParameters.Contains(parameter.name);
                var selected = EditorGUILayout.Toggle(isSelected, GUILayout.Width(60f));
                if (selected)
                    _saveablePresetParameters.Add(parameter.name);
                else
                    _saveablePresetParameters.Remove(parameter.name);

                GUILayout.Label(parameter.name, GUILayout.ExpandWidth(true));
                GUILayout.Label(parameter.valueType.ToString(), GUILayout.Width(ParameterTypeColumnWidth));
                var sourceLabel = GetFoundFromLabel(parameter.name, togglesByParameter.ContainsKey(parameter.name),
                    togglesByParameter);
                if (GUILayout.Button(sourceLabel, GUILayout.Width(110f)))
                    InspectParameterSource(parameter.name, togglesByParameter.ContainsKey(parameter.name));

                GUILayout.EndHorizontal();
                GUI.backgroundColor = previousBackgroundColor;
            }
            GUILayout.EndScrollView();

            GUILayout.Label($"{_saveablePresetParameters.Count} selected", EditorStyles.miniLabel);

            if (unconfiguredToggles.Count == 0)
                return;

            DrawListTitle("VRCFury Toggles Without Global Parameters");
            EditorGUILayout.HelpBox(
                "Create a global parameter for a toggle before selecting it as a saveable preset parameter.",
                MessageType.Info);
            _unconfiguredToggleScrollPos = GUILayout.BeginScrollView(_unconfiguredToggleScrollPos,
                GUILayout.Height(Mathf.Clamp(position.height * 0.2f, 60f, 140f)));
            rowIndex = 0;
            foreach (var toggle in unconfiguredToggles)
            {
                var previousBackgroundColor = GUI.backgroundColor;
                GUI.backgroundColor = GetAlternatingParameterRowColor(rowIndex++);
                GUILayout.BeginHorizontal(EditorStyles.helpBox);
                if (GUILayout.Button("Create Global Parameter", GUILayout.Width(160f)))
                    CreateGlobalParameter(toggle);
                GUILayout.Label(toggle.Name, GUILayout.ExpandWidth(true));
                GUILayout.Label(GetToggleParameterType(toggle.Model.GetType(), toggle.Model).ToString(),
                    GUILayout.Width(ParameterTypeColumnWidth));
                if (GUILayout.Button(toggle.Component.gameObject.name, GUILayout.Width(110f)))
                    InspectObject(toggle.Component.gameObject);
                GUILayout.EndHorizontal();
                GUI.backgroundColor = previousBackgroundColor;
            }
            GUILayout.EndScrollView();
        }

        private static void DrawSaveablePresetActionButton(string presetName, string action)
        {
            if (GUILayout.Button(action, GUILayout.Width(60f)))
                EditorGUIUtility.systemCopyBuffer =
                    CustomSavePresetAnimator.GetActionParameterName(presetName, action);
        }

        private bool CreateSaveablePreset(string presetName)
        {
            var availableParameters = GetPresetParameters()
                .Where(parameter => !parameter.name.StartsWith("Presets/") &&
                                    !parameter.name.StartsWith("Blend/"))
                .ToList();
            var sourceParameters = availableParameters
                .Where(parameter => _saveablePresetParameters.Contains(parameter.name))
                .Select(parameter => parameter.name)
                .ToList();
            var sourceTypes = new Dictionary<string, VRCExpressionParameters.ValueType>();
            foreach (var parameter in availableParameters)
            {
                if (!sourceTypes.ContainsKey(parameter.name))
                    sourceTypes.Add(parameter.name, parameter.valueType);
            }

            var error = CustomSavePresetAnimator.GetValidationError(_fx, _vrcParams, presetName,
                sourceParameters, sourceTypes);
            if (error != null)
            {
                EditorUtility.DisplayDialog("Unable to Create Saveable Preset", error, "OK");
                return false;
            }

            CustomSavePresetAnimator.Create(_fx, _vrcParams, presetName, sourceParameters, sourceTypes);
            _selectedIsSaveablePreset = true;
            _selectedSaveablePresetName = presetName.Trim();
            LoadSaveablePresetParameters(_selectedSaveablePresetName);
            _addNewPreset = false;
            _newPresetIsSaveable = false;
            return true;
        }

        private void UpdateSaveablePresetParameters()
        {
            var availableParameters = GetPresetParameters()
                .Where(parameter => !parameter.name.StartsWith("Presets/") &&
                                    !parameter.name.StartsWith("Blend/"))
                .ToList();
            var sourceParameters = availableParameters
                .Where(parameter => _saveablePresetParameters.Contains(parameter.name))
                .Select(parameter => parameter.name)
                .ToList();
            var sourceTypes = new Dictionary<string, VRCExpressionParameters.ValueType>();
            foreach (var parameter in availableParameters)
            {
                if (!sourceTypes.ContainsKey(parameter.name))
                    sourceTypes.Add(parameter.name, parameter.valueType);
            }

            var error = CustomSavePresetAnimator.GetUpdateValidationError(_fx, _vrcParams,
                _selectedSaveablePresetName, sourceParameters, sourceTypes);
            if (error != null)
            {
                EditorUtility.DisplayDialog("Unable to Update Saveable Preset", error, "OK");
                return;
            }

            CustomSavePresetAnimator.Update(_fx, _vrcParams, _selectedSaveablePresetName, sourceParameters,
                sourceTypes);
            _loadedSaveablePresetParameters.Clear();
            _loadedSaveablePresetParameters.UnionWith(_saveablePresetParameters);
        }

        private void ShowSaveablePresetRenameGUI()
        {
            using (new GUILayout.VerticalScope())
            {
                using (new EditorGUI.DisabledGroupScope(true))
                    EditorGUILayout.TextField("Old Name", _selectedSaveablePresetName);

                _newSaveablePresetName = EditorGUILayout.TextField("New Name", _newSaveablePresetName);
                if (GUILayout.Button("Rename"))
                {
                    var error = CustomSavePresetAnimator.GetRenameValidationError(_fx, _vrcParams,
                        _selectedSaveablePresetName, _newSaveablePresetName);
                    if (error != null)
                    {
                        EditorUtility.DisplayDialog("Unable to Rename Saveable Preset", error, "OK");
                        return;
                    }

                    if (EditorUtility.DisplayDialog("Rename Saveable Preset",
                            $"Rename \"{_selectedSaveablePresetName}\" to \"{_newSaveablePresetName.Trim()}\"? " +
                            "Update Expressions Menu controls that use its old parameter paths. The old saved values will not carry over.",
                            "Rename", "Cancel"))
                    {
                        CustomSavePresetAnimator.Rename(_fx, _vrcParams, _selectedSaveablePresetName,
                            _newSaveablePresetName.Trim());
                        _selectedSaveablePresetName = _newSaveablePresetName.Trim();
                        _renamePreset = false;
                        _newSaveablePresetName = "";
                    }
                }

                if (GUILayout.Button("Cancel"))
                {
                    _renamePreset = false;
                    _newSaveablePresetName = "";
                }
            }
        }

        private void ShowRenameGUI()
        {
#if PARAMETER_RENAMER_V1_1_0
            using (new GUILayout.VerticalScope())
            {
                var presetName = GetPresetName();
                using (new EditorGUI.DisabledGroupScope(true))
                {
                    EditorGUILayout.TextField("Old Name", presetName);
                }

                _newPresetName = EditorGUILayout.TextField("New Name", _newPresetName);

                if (GUILayout.Button("Rename"))
                {
                    if (EditorUtility.DisplayDialog("Confirm",
                            $"Are you sure you want to rename preset \"{presetName}\" to \"{_newPresetName}\"", "Yes",
                            "No")) ;
                    {
                        var parameterName = $"Presets/{_newPresetName}";

                        // Check if preset exists
                        bool paramExists = false;
                        foreach (var vrcParam in _vrcParams.parameters)
                        {
                            if (vrcParam.name == parameterName)
                            {
                                paramExists = true;
                                break;
                            }
                        }

                        foreach (var fxParam in _fx.parameters)
                        {
                            if (fxParam.name == parameterName)
                            {
                                paramExists = true;
                                break;
                            }
                        }

                        // Renaming SHiz
                        if (paramExists)
                        {
                            EditorUtility.DisplayDialog("Name already used", "New preset name is already used.", "OK");
                        }
                        else
                        {
                            Undo.RecordObject(_fx, "Rename Preset");
                            _presetsLayer.stateMachine.states[_selectedPresetIndex + 1].state.name = _newPresetName;
                            Core.Cleany(_fx);

                            ParameterRenamer.Show($"Presets/{presetName}", _avatar, $"Presets/{_newPresetName}", true);
                        }

                        _renamePreset = false;
                    }
                }
            }
#else
            EditorGUILayout.HelpBox("Parameter Renamer not installed.", MessageType.Error);
#endif
        }

        #endregion

        #region Methods

        private void UpdatePresetsList()
        {
            _currentPreset = _presets[_selectedPresetIndex + 1].state;
            _writeDefaults = _currentPreset.writeDefaultValues;
            var parameterDriver = _currentPreset.behaviours.OfType<VRCAvatarParameterDriver>().First();

            _presetsParameters.Clear();
            _selectedParametersToAdd.Clear();
            foreach (var vrcParamsParameter in GetPresetParameters())
            {
                if (vrcParamsParameter.name.StartsWith("Presets/") ||
                    vrcParamsParameter.name.StartsWith("Blend/"))
                    continue;

                var value = 0f;
                var isPreset = false;

                var presetParam =
                    parameterDriver.parameters.FirstOrDefault(p => p.name == vrcParamsParameter.name);
                if (presetParam != null)
                {
                    value = presetParam.value;
                    isPreset = true;
                }

                var presetParameter = new Preset(new VRC_AvatarParameterDriver.Parameter
                    {
                        name = vrcParamsParameter.name,
                        value = value
                    },
                    isPreset
                );
                _presetsParameters.Add(presetParameter);

            }
        }

        private void AskAddPresetsLayer()
        {
            EditorGUILayout.HelpBox("No presets layer found!", MessageType.Error);

            GUILayout.Label("Create one now?");
            if (GUILayout.Button("Create Presets Layer"))
            {
                AnimatorControllerLayer presetsLayer = new AnimatorControllerLayer
                {
                    name = "AwA - Presets - DO NOT TOUCH",
                    defaultWeight = 1f,
                    stateMachine = new AnimatorStateMachine
                        { name = "AwA - Presets - DO NOT TOUCH", hideFlags = HideFlags.HideInHierarchy }
                };
                presetsLayer.stateMachine.exitPosition = new Vector3(50f, 70f, 0f);

                // Add layer
                Undo.RecordObject(_fx, "Add Presets Layer");
                AssetDatabase.AddObjectToAsset(presetsLayer.stateMachine, AssetDatabase.GetAssetPath(_fx));
                _fx.AddLayer(presetsLayer);

                // add empty clip
                var emptyClip = AssetDatabase.LoadAssetAtPath<AnimationClip>(Path.Combine(
                    Path.GetDirectoryName(AssetDatabase.GetAssetPath(MonoScript.FromScriptableObject(this))),
                    "Empty Clip.anim"));
                if (emptyClip == null)
                {
                    Debug.LogError("Can't find 'Empty Clip' animation!");
                    return;
                }

                var emptyState = presetsLayer.stateMachine.AddState("Idle");
                emptyState.motion = emptyClip;

                Core.Cleany(_fx);
            }
        }

        private void AddPreset()
        {
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField("Preset Name", GUILayout.Width(100));
            _newPresetName = EditorGUILayout.TextField(_newPresetName);
            EditorGUILayout.EndHorizontal();

            if (_newPresetIsSaveable)
            {
                EditorGUILayout.HelpBox(
                    "Select the parameters this saveable preset should capture. VRCFury toggles need a global parameter first.",
                    MessageType.Info);

                DrawSaveablePresetParameterSelection();
                DrawSaveablePresets();
            }

            if (GUILayout.Button(_newPresetIsSaveable ? "Create Saveable Preset" : "Create Defined Preset",
                    GUILayout.ExpandWidth(true)))
            {
                if (_newPresetIsSaveable)
                {
                    if (CreateSaveablePreset(_newPresetName))
                        _newPresetName = "";
                }
                else
                {
                    AddDefinedPreset();
                }
            }

            if (_addNewPreset && GUILayout.Button("Cancel"))
            {
                _addNewPreset = false;
                _newPresetIsSaveable = false;
                _newPresetName = "";
                _saveablePresetParameters.Clear();
                if (_selectedIsSaveablePreset)
                    LoadSaveablePresetParameters(_selectedSaveablePresetName);
                else if (_selectedPresetIndex >= 0 && _selectedPresetIndex + 1 < _presets.Length)
                    UpdatePresetsList();
            }
        }

        private void AddDefinedPreset()
        {
            var emptyClip = AssetDatabase.LoadAssetAtPath<AnimationClip>(Path.Combine(
                Path.GetDirectoryName(AssetDatabase.GetAssetPath(MonoScript.FromScriptableObject(this))),
                "Empty Clip.anim"));
            if (emptyClip == null)
            {
                Debug.LogError("Can't find 'Empty Clip' animation!");
                return;
            }

            Undo.RecordObject(_fx, $"Add Preset: {_newPresetName}");

            var newPreset = _presetsLayer.stateMachine.AddState(_newPresetName);
            newPreset.motion = emptyClip;
            newPreset.writeDefaultValues = _writeDefaults;
            var parameterDriver = newPreset.AddStateMachineBehaviour<VRCAvatarParameterDriver>();
            parameterDriver.localOnly = true;

            var paramName = "Presets/" + _newPresetName;
            var paramExists = _vrcParams.parameters.Any(parameter => parameter.name == _newPresetName);
            if (!paramExists)
            {
                var newVRCParam = new VRCExpressionParameters.Parameter
                {
                    name = paramName,
                    valueType = VRCExpressionParameters.ValueType.Bool,
                    defaultValue = 0.0f,
                    saved = false,
                    networkSynced = false
                };
                _vrcParams.parameters = _vrcParams.parameters
                    .Concat(new[] { newVRCParam })
                    .ToArray();
                Core.Cleany(_vrcParams);
            }

            paramExists = _fx.parameters.Any(parameter => parameter.name == paramName);
            if (!paramExists)
            {
                _fx.AddParameter(new AnimatorControllerParameter
                {
                    type = AnimatorControllerParameterType.Bool,
                    name = paramName,
                    defaultBool = false
                });
            }

            var idleState = _presetsLayer.stateMachine.states
                .FirstOrDefault(state => state.state.name == "Idle")
                .state;
            if (idleState == null)
            {
                Debug.LogError("Can't find 'Idle' state!");
                Core.Cleany(_fx);
                return;
            }

            var newPresetState = _presetsLayer.stateMachine.states
                .FirstOrDefault(state => state.state.name == _newPresetName).state;
            if (newPresetState == null)
            {
                Debug.LogError("Can't find '" + _newPresetName + "' state!");
                Core.Cleany(_fx);
                return;
            }

            var idleStateTransition = idleState.AddTransition(newPresetState);
            idleStateTransition.conditions = new[]
            {
                new AnimatorCondition
                {
                    mode = AnimatorConditionMode.If,
                    parameter = paramName
                }
            };
            idleStateTransition.exitTime = 0f;
            idleStateTransition.hasExitTime = false;
            idleStateTransition.hasFixedDuration = true;
            idleStateTransition.duration = 0f;
            idleStateTransition.offset = 0f;
            idleStateTransition.interruptionSource = TransitionInterruptionSource.None;

            var newPresetTransition = newPresetState.AddExitTransition();
            newPresetTransition.conditions = new[]
            {
                new AnimatorCondition
                {
                    mode = AnimatorConditionMode.IfNot,
                    parameter = paramName
                }
            };
            newPresetTransition.exitTime = 0f;
            newPresetTransition.hasExitTime = false;
            newPresetTransition.hasFixedDuration = true;
            newPresetTransition.duration = 0f;
            newPresetTransition.offset = 0f;
            newPresetTransition.interruptionSource = TransitionInterruptionSource.None;

            _newPresetName = "";
            _addNewPreset = false;
            _newPresetIsSaveable = false;
            _selectedIsSaveablePreset = false;
            _selectedSaveablePresetName = "";
            _loadedSaveablePresetParameters.Clear();
            _currentPreset = newPresetState;
            _presetsParameters.Clear();
            _presets = _presetsLayer.stateMachine.states;
            _selectedPresetIndex = Array.FindIndex(_presets, state => state.state == newPresetState) - 1;
            UpdatePreset();
            Core.Cleany(_fx);
        }

        private void ListParams()
        {
            if (_currentPreset == null)
                return;

            var vrcFuryToggles = GetVRCFuryToggles();
            var vrcFuryTogglesByParameter = new Dictionary<string, VRCFuryToggleInfo>();
            foreach (var toggle in vrcFuryToggles)
            {
                var parameterName = GetToggleParameterName(toggle.Model.GetType(), toggle.Model);
                if (!string.IsNullOrWhiteSpace(parameterName) &&
                    !vrcFuryTogglesByParameter.ContainsKey(parameterName))
                    vrcFuryTogglesByParameter.Add(parameterName, toggle);
            }

            var unconfiguredToggles = vrcFuryToggles
                .Where(toggle => string.IsNullOrWhiteSpace(
                    GetToggleParameterName(toggle.Model.GetType(), toggle.Model)))
                .ToList();
            var vrcFuryParameterNames = new HashSet<string>(vrcFuryTogglesByParameter.Keys);
            var reservedHeight = 340f +
                                 (unconfiguredToggles.Count > 0 ? _unconfiguredToggleListHeight + 40f : 0f);

            DrawListTitle("Preset Parameters");
            DrawParameterListHeader("Action");
            var maximumPresetListHeight = Mathf.Max(100f, position.height - reservedHeight);
            _presetListHeight = Mathf.Clamp(_presetListHeight, 100f, maximumPresetListHeight);
            if (unconfiguredToggles.Count > 0)
            {
                var maximumUnconfiguredToggleListHeight =
                    Mathf.Max(60f, position.height - _presetListHeight - 360f);
                _unconfiguredToggleListHeight = Mathf.Clamp(_unconfiguredToggleListHeight, 60f,
                    maximumUnconfiguredToggleListHeight);
                reservedHeight = 340f + _unconfiguredToggleListHeight + 40f;
            }

            _scrollPos = GUILayout.BeginScrollView(_scrollPos, GUILayout.Height(_presetListHeight));
            var presetRowIndex = 0;
            foreach (var param in GetPresetParameters())
            {
                if (param.name.StartsWith("Presets/") || param.name.StartsWith("Blend/"))
                    continue;

                var preset = _presetsParameters.FirstOrDefault(p => p.Parameter.name == param.name);
                if (preset == null || !preset.Change)
                    continue;

                var isVrcFuryToggle = vrcFuryParameterNames.Contains(param.name);

                DrawPresetParameterRow(param, preset, isVrcFuryToggle, presetRowIndex++,
                    vrcFuryTogglesByParameter);
            }
            GUILayout.EndScrollView();

            DrawParameterListsSplitter(ref _presetListHeight, 100f, reservedHeight, false);

            DrawListTitle("Found Parameters");
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledGroupScope(_selectedParametersToAdd.Count == 0))
                {
                    if (GUILayout.Button("Add Selected", GUILayout.Width(120)))
                        AddSelectedParameters();
                }
                if (GUILayout.Button("Refetch Parameters", GUILayout.Width(150)))
                    RefetchParameters();
                GUILayout.Label($"{_selectedParametersToAdd.Count} selected", GUILayout.ExpandWidth(true));
            }

            DrawFoundParameterListHeader();
            var additionalToggleHeight = unconfiguredToggles.Count > 0
                ? _unconfiguredToggleListHeight + 40f
                : 0f;
            var foundListHeight = Mathf.Max(60f,
                position.height - _presetListHeight - additionalToggleHeight - 260f);
            _foundScrollPos = GUILayout.BeginScrollView(_foundScrollPos, GUILayout.Height(foundListHeight));
            var foundRowIndex = 0;
            foreach (var param in GetPresetParameters())
            {
                if (param.name.StartsWith("Presets/") || param.name.StartsWith("Blend/"))
                    continue;

                var preset = _presetsParameters.FirstOrDefault(p => p.Parameter.name == param.name);
                if (preset == null || preset.Change)
                    continue;

                var isVrcFuryToggle = vrcFuryParameterNames.Contains(param.name);

                var previousBackgroundColor = GUI.backgroundColor;
                GUI.backgroundColor = GetAlternatingParameterRowColor(foundRowIndex);
                GUILayout.BeginHorizontal(EditorStyles.helpBox);
                using (new GUILayout.HorizontalScope(GUILayout.Width(80)))
                {
                    GUILayout.Space(20f);
                    var isSelected = _selectedParametersToAdd.Contains(param.name);
                    var newSelected = EditorGUILayout.Toggle(isSelected, GUILayout.Width(60));
                    if (newSelected)
                        _selectedParametersToAdd.Add(param.name);
                    else
                        _selectedParametersToAdd.Remove(param.name);
                }
                GUILayout.Label(param.name, GUILayout.ExpandWidth(true));
                GUILayout.Label(param.valueType.ToString(), GUILayout.Width(ParameterTypeColumnWidth));
                var sourceLabel = GetFoundFromLabel(param.name, isVrcFuryToggle, vrcFuryTogglesByParameter);
                if (GUILayout.Button(sourceLabel, GUILayout.Width(110)))
                    InspectParameterSource(param.name, isVrcFuryToggle);
                GUILayout.EndHorizontal();
                GUI.backgroundColor = previousBackgroundColor;
                foundRowIndex++;
            }
            GUILayout.EndScrollView();

            if (unconfiguredToggles.Count > 0)
            {
                DrawParameterListsSplitter(ref _unconfiguredToggleListHeight, 60f,
                    Mathf.Max(60f, position.height - _presetListHeight - 360f), true);
                DrawListTitle("VRCFury Toggles Without Global Parameters");
                DrawUnconfiguredToggleListHeader();
                _unconfiguredToggleScrollPos = GUILayout.BeginScrollView(_unconfiguredToggleScrollPos,
                    GUILayout.Height(_unconfiguredToggleListHeight));
                var unconfiguredToggleRowIndex = 0;
                foreach (var toggle in unconfiguredToggles)
                {
                    var previousBackgroundColor = GUI.backgroundColor;
                    GUI.backgroundColor = GetAlternatingParameterRowColor(unconfiguredToggleRowIndex++);
                    GUILayout.BeginHorizontal(EditorStyles.helpBox);
                    if (GUILayout.Button("Create Global Parameter", GUILayout.Width(160)))
                        CreateGlobalParameter(toggle);
                    GUILayout.Label(toggle.Name, GUILayout.ExpandWidth(true));
                    GUILayout.Label(GetToggleParameterType(toggle.Model.GetType(), toggle.Model).ToString(),
                        GUILayout.Width(ParameterTypeColumnWidth));
                    if (GUILayout.Button(toggle.Component.gameObject.name, GUILayout.Width(110)))
                        InspectObject(toggle.Component.gameObject);
                    GUILayout.EndHorizontal();
                    GUI.backgroundColor = previousBackgroundColor;
                }
                GUILayout.EndScrollView();
            }
        }

        private static void DrawListTitle(string title)
        {
            GUILayout.Space(12f);
            if (_listTitleStyle == null)
                _listTitleStyle = new GUIStyle(EditorStyles.boldLabel) { fontSize = 14 };

            GUILayout.Label(title, _listTitleStyle);
            GUILayout.Space(12f);
        }

        private void DrawParameterListsSplitter(ref float listHeight, float minimumHeight, float maximumHeight,
            bool resizeLowerPanel)
        {
            var splitterRect = GUILayoutUtility.GetRect(0f, 6f, GUILayout.ExpandWidth(true));
            EditorGUI.DrawRect(splitterRect, new Color(0.35f, 0.35f, 0.35f, 0.7f));
            EditorGUIUtility.AddCursorRect(splitterRect, MouseCursor.ResizeVertical);

            var controlId = GUIUtility.GetControlID(FocusType.Passive);
            var currentEvent = Event.current;
            if (currentEvent.type == EventType.MouseDown && currentEvent.button == 0 &&
                splitterRect.Contains(currentEvent.mousePosition))
            {
                GUIUtility.hotControl = controlId;
                currentEvent.Use();
            }
            else if (currentEvent.type == EventType.MouseDrag && GUIUtility.hotControl == controlId)
            {
                var delta = resizeLowerPanel ? -currentEvent.delta.y : currentEvent.delta.y;
                listHeight = Mathf.Clamp(listHeight + delta, minimumHeight, Mathf.Max(minimumHeight, maximumHeight));
                Repaint();
                currentEvent.Use();
            }
            else if (currentEvent.type == EventType.MouseUp && GUIUtility.hotControl == controlId)
            {
                GUIUtility.hotControl = 0;
                currentEvent.Use();
            }
        }

        private void DrawParameterListHeader(string actionLabel)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label("Value", GUILayout.Width(60));
                GUILayout.Label("Parameter", GUILayout.ExpandWidth(true));
                GUILayout.Label("Type", GUILayout.Width(ParameterTypeColumnWidth));
                GUILayout.Label("Found From", GUILayout.Width(110));
                GUILayout.Label(actionLabel, GUILayout.Width(actionLabel == "Select" ? 60 : 90));
            }
        }

        private void DrawFoundParameterListHeader()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label("Select", GUILayout.Width(60));
                GUILayout.Label("Parameter", GUILayout.ExpandWidth(true));
                GUILayout.Label("Type", GUILayout.Width(ParameterTypeColumnWidth));
                GUILayout.Label("Found From", GUILayout.Width(110));
            }
        }

        private void DrawUnconfiguredToggleListHeader()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label("Action", GUILayout.Width(160));
                GUILayout.Label("Parameter", GUILayout.ExpandWidth(true));
                GUILayout.Label("Type", GUILayout.Width(ParameterTypeColumnWidth));
                GUILayout.Label("Found From", GUILayout.Width(110));
            }
        }

        private static string GetFoundFromLabel(string parameterName, bool isVrcFuryToggle,
            Dictionary<string, VRCFuryToggleInfo> vrcFuryTogglesByParameter)
        {
            if (!isVrcFuryToggle)
                return "FX Controller";

            return vrcFuryTogglesByParameter.TryGetValue(parameterName, out var toggle)
                ? toggle.Component.gameObject.name
                : "VRCFury Toggle";
        }

        private void DrawPresetParameterRow(VRCExpressionParameters.Parameter param, Preset preset,
            bool isVrcFuryToggle, int rowIndex,
            Dictionary<string, VRCFuryToggleInfo> vrcFuryTogglesByParameter)
        {
            var previousBackgroundColor = GUI.backgroundColor;
            var previousColor = GUI.color;
            GUI.backgroundColor = GetAlternatingParameterRowColor(rowIndex);

            GUILayout.BeginHorizontal(EditorStyles.helpBox);
            GUILayout.Space(12f);
            GUI.color = preset.Modified ? Color.yellow : Color.white;
            switch (param.valueType)
            {
                case VRCExpressionParameters.ValueType.Bool:
                    var newBoolValue = EditorGUILayout.Toggle(Convert.ToBoolean(preset.Parameter.value),
                        GUILayout.Width(60));
                    if (preset.Parameter.value != Convert.ToSingle(newBoolValue))
                    {
                        preset.Parameter.value = Convert.ToSingle(newBoolValue);
                        preset.Modified = true;
                    }
                    break;
                case VRCExpressionParameters.ValueType.Int:
                    var newIntValue = EditorGUILayout.IntField((int)preset.Parameter.value, GUILayout.Width(60));
                    if (preset.Parameter.value != newIntValue)
                    {
                        preset.Parameter.value = newIntValue;
                        preset.Modified = true;
                    }
                    break;
                case VRCExpressionParameters.ValueType.Float:
                    var newFloatValue = EditorGUILayout.FloatField(preset.Parameter.value, GUILayout.Width(60));
                    if (preset.Parameter.value != newFloatValue)
                    {
                        preset.Parameter.value = newFloatValue;
                        preset.Modified = true;
                    }
                    break;
                default:
                    EditorGUILayout.TextArea(preset.Parameter.value.ToString(), GUILayout.Width(60));
                    break;
            }

            GUI.color = previousColor;
                    GUILayout.Label(param.name, GUILayout.ExpandWidth(true));
                    GUILayout.Label(param.valueType.ToString(), GUILayout.Width(ParameterTypeColumnWidth));
            var sourceLabel = GetFoundFromLabel(param.name, isVrcFuryToggle, vrcFuryTogglesByParameter);
            if (GUILayout.Button(sourceLabel, GUILayout.Width(110)))
                InspectParameterSource(param.name, isVrcFuryToggle);
            if (GUILayout.Button("Remove", GUILayout.Width(90)))
            {
                preset.Change = false;
                preset.Modified = true;
                _selectedParametersToAdd.Remove(param.name);
            }
            GUILayout.EndHorizontal();
            GUI.backgroundColor = previousBackgroundColor;
        }

        private void InspectParameterSource(string parameterName, bool isVrcFuryToggle)
        {
            if (!isVrcFuryToggle)
            {
                InspectObject(_fx);
                return;
            }

            var toggle = GetVRCFuryToggles().FirstOrDefault(candidate =>
                GetToggleParameterName(candidate.Model.GetType(), candidate.Model) == parameterName);
            if (toggle != null)
                InspectObject(toggle.Component.gameObject);
        }

        private static void InspectObject(UnityEngine.Object target)
        {
            if (!target)
                return;

            Selection.activeObject = target;
            EditorGUIUtility.PingObject(target);
        }

        private static Color GetAlternatingParameterRowColor(int rowIndex)
        {
            return rowIndex % 2 == 0 ? Color.white : new Color(0.82f, 0.82f, 0.82f, 1f);
        }

        private void AddSelectedParameters()
        {
            foreach (var preset in _presetsParameters.Where(preset => _selectedParametersToAdd.Contains(preset.Parameter.name)))
            {
                preset.Change = true;
                preset.Modified = true;
            }

            _selectedParametersToAdd.Clear();
        }

        private void RefetchParameters()
        {
            if (!_currentPreset)
                return;

            var parameterDriver = _currentPreset.behaviours.OfType<VRCAvatarParameterDriver>().First();
            var refreshedParameters = new List<Preset>();
            var refreshedNames = new HashSet<string>();

            foreach (var parameter in GetPresetParameters())
            {
                if (parameter.name.StartsWith("Presets/") || parameter.name.StartsWith("Blend/"))
                    continue;

                refreshedNames.Add(parameter.name);
                var existing = _presetsParameters.FirstOrDefault(preset => preset.Parameter.name == parameter.name);
                if (existing != null)
                {
                    refreshedParameters.Add(existing);
                    continue;
                }

                var presetParameter = parameterDriver.parameters.FirstOrDefault(preset => preset.name == parameter.name);
                refreshedParameters.Add(new Preset(new VRC_AvatarParameterDriver.Parameter
                {
                    name = parameter.name,
                    value = presetParameter?.value ?? 0f
                }, presetParameter != null));
            }

            refreshedParameters.AddRange(_presetsParameters.Where(preset =>
                preset.Change && !refreshedNames.Contains(preset.Parameter.name)));

            _presetsParameters.Clear();
            _presetsParameters.AddRange(refreshedParameters);
            _selectedParametersToAdd.Clear();
        }

        private List<VRCExpressionParameters.Parameter> GetPresetParameters()
        {
            var parameters = _vrcParams.parameters
                .Where(parameter => !parameter.name.StartsWith("SA/", StringComparison.Ordinal))
                .Select(parameter => new VRCExpressionParameters.Parameter
            {
                name = parameter.name,
                valueType = parameter.valueType
            }).ToList();

            foreach (var toggle in GetVRCFuryToggles())
            {
                var parameterName = GetToggleParameterName(toggle.Model.GetType(), toggle.Model);
                if (string.IsNullOrWhiteSpace(parameterName))
                    continue;

                var existingParameter = parameters.FirstOrDefault(parameter => parameter.name == parameterName);
                var parameterType = GetToggleParameterType(toggle.Model.GetType(), toggle.Model);
                if (existingParameter != null)
                {
                    existingParameter.valueType = parameterType;
                    continue;
                }

                parameters.Add(new VRCExpressionParameters.Parameter
                {
                    name = parameterName,
                    valueType = parameterType
                });
            }

            return parameters;
        }

        private static VRCExpressionParameters.ValueType GetToggleParameterType(System.Type toggleType, object toggle)
        {
            var sliderField = toggleType.GetField("slider",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            return sliderField?.GetValue(toggle) is bool isSlider && isSlider
                ? VRCExpressionParameters.ValueType.Float
                : VRCExpressionParameters.ValueType.Bool;
        }

        private List<VRCFuryToggleInfo> GetVRCFuryToggles()
        {
            var toggles = new List<VRCFuryToggleInfo>();
            foreach (var component in _avatar.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (component == null || component.GetType().FullName != "VF.Model.VRCFury")
                    continue;

                var serializedComponent = new SerializedObject(component);
                var content = serializedComponent.FindProperty("content");
                var model = content != null && content.propertyType == SerializedPropertyType.ManagedReference
                    ? content.managedReferenceValue
                    : null;
                if (model == null || model.GetType().Name != "Toggle")
                    continue;

                var nameField = model.GetType().GetField("name",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                var toggleName = nameField?.GetValue(model) as string;
                if (string.IsNullOrWhiteSpace(toggleName) ||
                    !toggleName.Split('/').Any(part => !string.IsNullOrWhiteSpace(part)))
                    continue;

                toggles.Add(new VRCFuryToggleInfo
                {
                    Component = component,
                    Model = model,
                    Name = toggleName.Trim()
                });
            }

            return toggles;
        }

        private void CreateGlobalParameter(VRCFuryToggleInfo toggle)
        {
            var serializedComponent = new SerializedObject(toggle.Component);
            var content = serializedComponent.FindProperty("content");
            var useGlobalParameter = content?.FindPropertyRelative("useGlobalParam");
            var globalParameter = content?.FindPropertyRelative("globalParam");
            if (useGlobalParameter == null || globalParameter == null)
            {
                useGlobalParameter = content?.FindPropertyRelative("enableDriveGlobalParam");
                globalParameter = content?.FindPropertyRelative("driveGlobalParam");
            }

            if (useGlobalParameter == null || globalParameter == null)
            {
                EditorUtility.DisplayDialog("Unable to Create Global Parameter",
                    "This VRCFury version does not expose a supported global parameter setting for this toggle.", "OK");
                return;
            }

            var usedNames = new HashSet<string>(_vrcParams.parameters.Select(parameter => parameter.name));
            usedNames.UnionWith(_fx.parameters.Select(parameter => parameter.name));
            foreach (var existingToggle in GetVRCFuryToggles())
            {
                var existingName = GetToggleParameterName(existingToggle.Model.GetType(), existingToggle.Model);
                if (!string.IsNullOrWhiteSpace(existingName))
                    usedNames.Add(existingName);
            }

            var baseName = toggle.Name.Split('/').LastOrDefault(part => !string.IsNullOrWhiteSpace(part))?.Trim();
            if (string.IsNullOrWhiteSpace(baseName))
                baseName = "Toggle";

            var parameterName = baseName;
            for (var suffix = 2; usedNames.Contains(parameterName); suffix++)
                parameterName = $"{baseName} {suffix}";

            Undo.RecordObject(toggle.Component, "Create VRCFury Global Parameter");
            useGlobalParameter.boolValue = true;
            globalParameter.stringValue = parameterName;
            serializedComponent.ApplyModifiedProperties();
            EditorUtility.SetDirty(toggle.Component);
            _presets = _presetsLayer.stateMachine.states;
            if (_selectedPresetIndex >= 0 && _selectedPresetIndex + 1 < _presets.Length)
                UpdatePresetsList();
            Repaint();
        }

        private sealed class VRCFuryToggleInfo
        {
            public MonoBehaviour Component;
            public object Model;
            public string Name;
        }

        private static string GetToggleParameterName(System.Type toggleType, object toggle)
        {
            var useGlobalParam = toggleType.GetField("useGlobalParam",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            var globalParam = toggleType.GetField("globalParam",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (useGlobalParam?.GetValue(toggle) is bool useGlobal && useGlobal &&
                globalParam?.GetValue(toggle) is string globalName && !string.IsNullOrWhiteSpace(globalName))
                return globalName;

            var enableDriveGlobalParam = toggleType.GetField("enableDriveGlobalParam",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            var driveGlobalParam = toggleType.GetField("driveGlobalParam",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (enableDriveGlobalParam?.GetValue(toggle) is bool enableDrive && enableDrive &&
                driveGlobalParam?.GetValue(toggle) is string driveName && !string.IsNullOrWhiteSpace(driveName))
                return driveName;

            return null;
        }

        private void NewPreset(bool isSaveable)
        {
            if (HasUnsavedPresetChanges() &&
                !EditorUtility.DisplayDialog("Unsaved Changes",
                    "You have unsaved changes in the current preset. Do you want to discard them?",
                    "Discard Changes", "Cancel"))
                return;

            _newPresetName = "";
            _newPresetIsSaveable = isSaveable;
            _saveablePresetParameters.Clear();
            _addNewPreset = true;
        }

        private void UpdatePreset()
        {
            if (!_currentPreset)
                return;

            Debug.Log("Update Preset: " + _currentPreset.name);
            var parameterDriver = _currentPreset.behaviours.OfType<VRCAvatarParameterDriver>().First();

            Undo.RecordObject(parameterDriver, $"Update Preset: {_currentPreset.name}");
            parameterDriver.parameters.Clear();

            foreach (var preset in _presetsParameters)
            {
                // Skip if the parameter shouldn't be changed by the preset
                if (!preset.Change)
                    continue;

                parameterDriver.parameters.Add(preset.Parameter);
            }

            parameterDriver.parameters.Add(new VRC_AvatarParameterDriver.Parameter
            {
                name = "Presets/" + _currentPreset.name,
                value = 0f
            });

            Core.Cleany(parameterDriver);
            UpdatePresetsList();
        }

        private void CopyParamsFromPreset(AnimatorState sourcePreset)
        {
            if (!_currentPreset || !sourcePreset)
                return;

            var sourceDriver = sourcePreset.behaviours.OfType<VRCAvatarParameterDriver>().FirstOrDefault();
            var targetDriver = _currentPreset.behaviours.OfType<VRCAvatarParameterDriver>().FirstOrDefault();
            if (sourceDriver == null || targetDriver == null)
            {
                EditorUtility.DisplayDialog("Unable to Copy Parameters",
                    "The source or selected preset is missing its parameter driver.", "OK");
                return;
            }

            var confirmationMessage =
                $"Copying parameters from \"{sourcePreset.name}\" will overwrite the current parameters in \"{_currentPreset.name}\".";
            if (_presetsParameters.Any(parameter => parameter.Modified))
                confirmationMessage += "\n\nAny unsaved changes to the current preset will also be discarded.";

            if (!EditorUtility.DisplayDialog("Overwrite Preset Parameters", confirmationMessage,
                    "Copy Parameters", "Cancel"))
                return;

            Undo.RecordObject(targetDriver, $"Copy Parameters from {sourcePreset.name}");
            targetDriver.parameters.Clear();
            foreach (var parameter in sourceDriver.parameters)
            {
                if (parameter.name.StartsWith("Presets/") || parameter.name.StartsWith("Blend/"))
                    continue;

                targetDriver.parameters.Add(new VRC_AvatarParameterDriver.Parameter
                {
                    name = parameter.name,
                    value = parameter.value
                });
            }

            targetDriver.parameters.Add(new VRC_AvatarParameterDriver.Parameter
            {
                name = "Presets/" + _currentPreset.name,
                value = 0f
            });

            Core.Cleany(targetDriver);
            UpdatePresetsList();
        }

        private void RenamePreset()
        {
            if (_selectedIsSaveablePreset)
            {
                _newSaveablePresetName = _selectedSaveablePresetName;
                _renamePreset = true;
                return;
            }

#if PARAMETER_RENAMER_V1_1_0
            _renamePreset = true;
#else
            EditorUtility.DisplayDialog("Install Parameter Renamer",
                "To rename a preset you need to install Parameter Renamer v1.1.0 or later from VCC.",
                "OK");
#endif
        }

        private void DeletePreset()
        {
            if (_selectedIsSaveablePreset)
            {
                if (DeleteSaveablePreset())
                    GUIUtility.ExitGUI();
                return;
            }

            var presetName = GetPresetName();
            if (EditorUtility.DisplayDialog("Confirm",
                    $"Are you sure you want to delete preset \"{presetName}\"?\nThis will not remove it from any menus you made have had the preset added to.",
                    "Yes",
                    "No"))
            {
                var objects = new UnityEngine.Object[] { _fx, _vrcParams };
                Undo.RecordObjects(objects, $"Delete Preset: {presetName}");

                var parameterName = $"Presets/{presetName}";

                // Remove state from Presets Layer
                var presetState = _presetsLayer.stateMachine.states
                    .FirstOrDefault(state => state.state != null && state.state.name == presetName).state;

                if (presetState != null)
                {
                    RemoveTransitionsToState(_presetsLayer.stateMachine, presetState);
                    _presetsLayer.stateMachine.RemoveState(presetState);
                }

                // Remove from fx parameters
                var parameterIndex = _fx.parameters.ToList().FindIndex(p => p.name == parameterName);

                if (parameterIndex != -1)
                    _fx.RemoveParameter(parameterIndex);

                // Remove from VRC parameters
                var newParamsList = new List<VRCExpressionParameters.Parameter>();
                foreach (var param in _vrcParams.parameters)
                {
                    if (param.name != parameterName)
                        newParamsList.Add(param);
                }

                _vrcParams.parameters = newParamsList.ToArray();

                Core.CleanObjects(objects);
                _presets = _presetsLayer.stateMachine.states;
                _selectedPresetIndex = 0;

                if (_presets.Length > 1)
                    UpdatePresetsList();
                else
                    _currentPreset = null;
            }
        }

        private bool DeleteSaveablePreset()
        {
            var presetName = _selectedSaveablePresetName;
            if (!EditorUtility.DisplayDialog("Delete Saveable Preset",
                    $"Are you sure you want to delete \"{presetName}\"? Any Expressions Menu controls using its parameter paths will stop working.",
                    "Delete", "Cancel"))
                return false;

            CustomSavePresetAnimator.Delete(_fx, _vrcParams, presetName);
            _selectedIsSaveablePreset = false;
            _selectedSaveablePresetName = "";
            _saveablePresetParameters.Clear();
            _loadedSaveablePresetParameters.Clear();
            _presets = _presetsLayer.stateMachine.states;
            return true;
        }

        private static void RemoveTransitionsToState(AnimatorStateMachine stateMachine, AnimatorState targetState)
        {
            foreach (var childState in stateMachine.states)
            {
                if (childState.state == null)
                    continue;

                foreach (var transition in childState.state.transitions)
                {
                    if (transition.destinationState == targetState)
                        childState.state.RemoveTransition(transition);
                }
            }

            foreach (var transition in stateMachine.anyStateTransitions)
            {
                if (transition.destinationState == targetState)
                    stateMachine.RemoveAnyStateTransition(transition);
            }

            foreach (var transition in stateMachine.entryTransitions)
            {
                if (transition.destinationState == targetState)
                    stateMachine.RemoveEntryTransition(transition);
            }

            foreach (var childStateMachine in stateMachine.stateMachines)
            {
                if (childStateMachine.stateMachine != null)
                    RemoveTransitionsToState(childStateMachine.stateMachine, targetState);
            }
        }

        private string GetPresetName()
        {
            return _presets[_selectedPresetIndex + 1].state.name;
        }

        #endregion
    }
}