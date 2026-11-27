using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using VRC.SDKBase;

namespace AwAVR.PresetCreator
{
    internal static class CustomSavePresetAnimator
    {
        private const string LayerName = "AwA - Custom Save Presets - DO NOT TOUCH";
        private const string ParameterPrefix = "SA";
        private const string SaveStateSuffix = " - Save";

        public static string GetActionParameterName(string presetName, string action)
        {
            return $"{ParameterPrefix}/{presetName}/{action}";
        }

        public static List<string> GetPresetNames(AnimatorController controller)
        {
            var layer = controller.layers.FirstOrDefault(candidate => candidate.name == LayerName);
            if (layer == null || layer.stateMachine == null)
                return new List<string>();

            return layer.stateMachine.states
                .Where(child => child.state != null && child.state.name.EndsWith(SaveStateSuffix, StringComparison.Ordinal))
                .Select(child => child.state.name.Substring(0, child.state.name.Length - SaveStateSuffix.Length))
                .Distinct(StringComparer.Ordinal)
                .ToList();
        }

        public static List<string> GetSourceParameterNames(AnimatorController controller, string presetName)
        {
            var saveState = GetState(controller, $"{presetName}{SaveStateSuffix}");
            var driver = saveState ? saveState.behaviours.OfType<VRCAvatarParameterDriver>().FirstOrDefault() : null;
            if (driver == null)
                return new List<string>();

            var storagePrefix = $"{ParameterPrefix}/{presetName}/";
            return driver.parameters
                .Where(parameter => parameter.type == VRC_AvatarParameterDriver.ChangeType.Copy &&
                                    parameter.name.StartsWith(storagePrefix, StringComparison.Ordinal))
                .Select(parameter => parameter.name.Substring(storagePrefix.Length))
                .Distinct(StringComparer.Ordinal)
                .ToList();
        }

        public static string GetValidationError(AnimatorController controller,
            VRCExpressionParameters expressionParameters, string presetName, IEnumerable<string> sourceNames,
            IDictionary<string, VRCExpressionParameters.ValueType> sourceTypes)
        {
            if (!controller || !expressionParameters)
                return "An FX controller and Expression Parameters asset are required.";

            presetName = presetName?.Trim();
            if (string.IsNullOrWhiteSpace(presetName) || presetName.Contains("/"))
                return "Enter a preset name that is not empty and does not contain '/'.";

            if (GetPresetNames(controller).Contains(presetName, StringComparer.Ordinal))
                return $"A saveable preset named '{presetName}' already exists.";

            var selectedNames = sourceNames
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (selectedNames.Count == 0)
                return "Select at least one parameter to save.";

            var existingNames = new HashSet<string>(controller.parameters.Select(parameter => parameter.name),
                StringComparer.Ordinal);
            if (expressionParameters.parameters != null)
                existingNames.UnionWith(expressionParameters.parameters
                    .Where(parameter => parameter != null)
                    .Select(parameter => parameter.name));

            var requiredNames = new List<string>
            {
                GetActionParameterName(presetName, "Load"),
                GetActionParameterName(presetName, "Save"),
                GetActionParameterName(presetName, "Reset"),
                GetActionParameterName(presetName, "Has Saved")
            };

            foreach (var sourceName in selectedNames)
            {
                if (!sourceTypes.ContainsKey(sourceName))
                    return $"The parameter '{sourceName}' no longer exists in the available parameter list.";

                var sourceType = sourceTypes[sourceName];
                if (!IsSupportedParameterType(sourceType))
                    return $"The parameter '{sourceName}' has an unsupported type.";

                var existingSource = controller.parameters.FirstOrDefault(parameter => parameter.name == sourceName);
                if (existingSource != null &&
                    existingSource.type != GetAnimatorParameterType(sourceType))
                    return $"The controller parameter '{sourceName}' has a different type than its Expression Parameter.";

                requiredNames.Add(GetActionParameterName(presetName, sourceName));
            }

            var collision = requiredNames.FirstOrDefault(existingNames.Contains);
            if (collision != null)
                return $"The generated parameter '{collision}' is already in use.";

            return null;
        }

        public static string GetUpdateValidationError(AnimatorController controller,
            VRCExpressionParameters expressionParameters, string presetName, IEnumerable<string> sourceNames,
            IDictionary<string, VRCExpressionParameters.ValueType> sourceTypes)
        {
            if (!controller || !expressionParameters ||
                !GetPresetNames(controller).Contains(presetName, StringComparer.Ordinal))
                return "The selected saveable preset could not be found.";

            var selectedNames = sourceNames
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (selectedNames.Count == 0)
                return "Select at least one parameter to save.";

            var states = new[]
            {
                GetState(controller, $"{presetName} - Load"),
                GetState(controller, $"{presetName} - Load (Not Saved)"),
                GetState(controller, $"{presetName} - Save"),
                GetState(controller, $"{presetName} - Reset")
            };
            if (states.Any(state => !state || state.behaviours.OfType<VRCAvatarParameterDriver>().FirstOrDefault() == null))
                return "The selected saveable preset is missing animator states or parameter drivers.";

            var oldStorageNames = new HashSet<string>(
                GetSourceParameterNames(controller, presetName)
                    .Select(name => GetActionParameterName(presetName, name)),
                StringComparer.Ordinal);
            var usedNames = new HashSet<string>(controller.parameters.Select(parameter => parameter.name),
                StringComparer.Ordinal);
            if (expressionParameters.parameters != null)
                usedNames.UnionWith(expressionParameters.parameters
                    .Where(parameter => parameter != null)
                    .Select(parameter => parameter.name));
            usedNames.ExceptWith(oldStorageNames);

            foreach (var sourceName in selectedNames)
            {
                if (!sourceTypes.TryGetValue(sourceName, out var sourceType))
                    return $"The parameter '{sourceName}' no longer exists in the available parameter list.";
                if (!IsSupportedParameterType(sourceType))
                    return $"The parameter '{sourceName}' has an unsupported type.";

                var existingSource = controller.parameters.FirstOrDefault(parameter => parameter.name == sourceName);
                if (existingSource != null &&
                    existingSource.type != GetAnimatorParameterType(sourceType))
                    return $"The controller parameter '{sourceName}' has a different type than its Expression Parameter.";

                var storageName = GetActionParameterName(presetName, sourceName);
                if (usedNames.Contains(storageName))
                    return $"The generated parameter '{storageName}' is already in use.";
            }

            return null;
        }

        public static void Create(AnimatorController controller, VRCExpressionParameters expressionParameters,
            string presetName, IEnumerable<string> sourceNames,
            IDictionary<string, VRCExpressionParameters.ValueType> sourceTypes)
        {
            presetName = presetName.Trim();
            var selectedNames = sourceNames
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.Ordinal)
                .ToList();

            Undo.RecordObjects(new UnityEngine.Object[] { controller, expressionParameters },
                $"Create Saveable Preset: {presetName}");

            foreach (var sourceName in selectedNames)
            {
                if (controller.parameters.All(parameter => parameter.name != sourceName))
                    controller.AddParameter(CreateControllerParameter(sourceName, sourceTypes[sourceName]));
            }

            var layer = GetOrCreateLayer(controller);
            Undo.RecordObject(layer.stateMachine, $"Create Saveable Preset: {presetName}");
            CreatePresetStates(controller, layer.stateMachine, expressionParameters, presetName, selectedNames);

            Core.Cleany(layer.stateMachine);
            Core.Cleany(controller);
            Core.Cleany(expressionParameters);
        }

        public static void Update(AnimatorController controller, VRCExpressionParameters expressionParameters,
            string presetName, IEnumerable<string> sourceNames,
            IDictionary<string, VRCExpressionParameters.ValueType> sourceTypes)
        {
            var validationError = GetUpdateValidationError(controller, expressionParameters, presetName, sourceNames,
                sourceTypes);
            if (validationError != null)
                throw new InvalidOperationException(validationError);

            var selectedNames = sourceNames
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            var oldNames = GetSourceParameterNames(controller, presetName);
            var oldStorageNames = new HashSet<string>(
                oldNames.Select(name => GetActionParameterName(presetName, name)),
                StringComparer.Ordinal);
            var newStorageNames = new HashSet<string>(
                selectedNames.Select(name => GetActionParameterName(presetName, name)),
                StringComparer.Ordinal);
            var removedStorageNames = new HashSet<string>(oldStorageNames, StringComparer.Ordinal);
            removedStorageNames.ExceptWith(newStorageNames);

            Undo.RecordObjects(new UnityEngine.Object[] { controller, expressionParameters },
                $"Update Saveable Preset: {presetName}");
            var layer = controller.layers.First(candidate => candidate.name == LayerName);
            Undo.RecordObject(layer.stateMachine, $"Update Saveable Preset: {presetName}");

            foreach (var sourceName in selectedNames)
            {
                if (controller.parameters.All(parameter => parameter.name != sourceName))
                    controller.AddParameter(CreateControllerParameter(sourceName, sourceTypes[sourceName]));

                var storageName = GetActionParameterName(presetName, sourceName);
                if (controller.parameters.All(parameter => parameter.name != storageName))
                    controller.AddParameter(CreateControllerParameter(storageName,
                        VRCExpressionParameters.ValueType.Float));
                if (expressionParameters.parameters == null ||
                    expressionParameters.parameters.All(parameter => parameter == null || parameter.name != storageName))
                {
                    AddExpressionParameter(expressionParameters, storageName,
                        VRCExpressionParameters.ValueType.Float, 0f, true);
                }
            }

            foreach (var storageName in removedStorageNames)
            {
                var parameterIndex = Array.FindIndex(controller.parameters,
                    parameter => parameter.name == storageName);
                if (parameterIndex >= 0)
                    controller.RemoveParameter(parameterIndex);
            }

            if (expressionParameters.parameters != null)
            {
                expressionParameters.parameters = expressionParameters.parameters
                    .Where(parameter => parameter == null || !removedStorageNames.Contains(parameter.name))
                    .ToArray();
            }

            var baseParameter = $"{ParameterPrefix}/{presetName}";
            var loadState = GetState(controller, $"{presetName} - Load");
            var loadNotSavedState = GetState(controller, $"{presetName} - Load (Not Saved)");
            var saveState = GetState(controller, $"{presetName} - Save");
            var resetState = GetState(controller, $"{presetName} - Reset");

            RewriteLoadBehavior(GetDriver(loadState), selectedNames, baseParameter);
            RewriteTriggerResetBehavior(GetDriver(loadNotSavedState), baseParameter, "Load");
            RewriteSaveBehavior(GetDriver(saveState), selectedNames, baseParameter);
            RewriteResetBehavior(GetDriver(resetState), selectedNames, baseParameter);

            Core.Cleany(layer.stateMachine);
            Core.Cleany(controller);
            Core.Cleany(expressionParameters);
        }

        public static string GetRenameValidationError(AnimatorController controller,
            VRCExpressionParameters expressionParameters, string oldName, string newName)
        {
            if (!controller || !expressionParameters ||
                !GetPresetNames(controller).Contains(oldName, StringComparer.Ordinal))
                return "The selected saveable preset could not be found.";

            newName = newName?.Trim();
            if (string.IsNullOrWhiteSpace(newName) || newName.Contains("/"))
                return "Enter a new name that is not empty and does not contain '/'.";
            if (string.Equals(oldName, newName, StringComparison.Ordinal))
                return null;
            if (GetPresetNames(controller).Contains(newName, StringComparer.Ordinal))
                return $"A saveable preset named '{newName}' already exists.";

            var oldPrefix = $"{ParameterPrefix}/{oldName}/";
            var newPrefix = $"{ParameterPrefix}/{newName}/";
            var usedNames = new HashSet<string>(controller.parameters.Select(parameter => parameter.name),
                StringComparer.Ordinal);
            if (expressionParameters.parameters != null)
                usedNames.UnionWith(expressionParameters.parameters
                    .Where(parameter => parameter != null)
                    .Select(parameter => parameter.name));
            usedNames.RemoveWhere(parameterName => parameterName.StartsWith(oldPrefix, StringComparison.Ordinal));

            var namesToRename = new[]
            {
                "Load",
                "Save",
                "Reset",
                "Has Saved"
            }.Select(action => $"{ParameterPrefix}/{newName}/{action}")
                .Concat(GetSourceParameterNames(controller, oldName)
                    .Select(sourceName => $"{newPrefix}{sourceName}"));
            var collision = namesToRename.FirstOrDefault(usedNames.Contains);
            return collision == null ? null : $"The generated parameter '{collision}' is already in use.";
        }

        public static void Rename(AnimatorController controller, VRCExpressionParameters expressionParameters,
            string oldName, string newName)
        {
            newName = newName.Trim();
            var validationError = GetRenameValidationError(controller, expressionParameters, oldName, newName);
            if (validationError != null)
                throw new InvalidOperationException(validationError);
            if (oldName == newName)
                return;

            var layer = controller.layers.First(candidate => candidate.name == LayerName);
            var stateMachine = layer.stateMachine;
            Undo.RecordObjects(new UnityEngine.Object[] { controller, expressionParameters, stateMachine },
                $"Rename Saveable Preset: {oldName}");

            var oldPrefix = $"{ParameterPrefix}/{oldName}/";
            var newPrefix = $"{ParameterPrefix}/{newName}/";
            var controllerParameters = controller.parameters;
            foreach (var parameter in controllerParameters)
            {
                if (parameter.name.StartsWith(oldPrefix, StringComparison.Ordinal))
                    parameter.name = newPrefix + parameter.name.Substring(oldPrefix.Length);
            }
            controller.parameters = controllerParameters;

            if (expressionParameters.parameters != null)
            {
                foreach (var parameter in expressionParameters.parameters)
                {
                    if (parameter != null && parameter.name.StartsWith(oldPrefix, StringComparison.Ordinal))
                        parameter.name = newPrefix + parameter.name.Substring(oldPrefix.Length);
                }
            }

            foreach (var child in stateMachine.states)
            {
                var state = child.state;
                if (!state)
                    continue;

                Undo.RecordObject(state, $"Rename Saveable Preset: {oldName}");
                if (GetPresetStateNames(oldName).Contains(state.name, StringComparer.Ordinal))
                    state.name = newName + state.name.Substring(oldName.Length);

                foreach (var transition in state.transitions)
                {
                    Undo.RecordObject(transition, $"Rename Saveable Preset: {oldName}");
                    var conditions = transition.conditions;
                    for (var index = 0; index < conditions.Length; index++)
                    {
                        if (!string.IsNullOrEmpty(conditions[index].parameter) &&
                            conditions[index].parameter.StartsWith(oldPrefix, StringComparison.Ordinal))
                            conditions[index].parameter =
                                newPrefix + conditions[index].parameter.Substring(oldPrefix.Length);
                    }
                    transition.conditions = conditions;
                }

                foreach (var driver in state.behaviours.OfType<VRCAvatarParameterDriver>())
                {
                    Undo.RecordObject(driver, $"Rename Saveable Preset: {oldName}");
                    for (var index = 0; index < driver.parameters.Count; index++)
                    {
                        var parameter = driver.parameters[index];
                        if (!string.IsNullOrEmpty(parameter.name) &&
                            parameter.name.StartsWith(oldPrefix, StringComparison.Ordinal))
                            parameter.name = newPrefix + parameter.name.Substring(oldPrefix.Length);
                        if (!string.IsNullOrEmpty(parameter.source) &&
                            parameter.source.StartsWith(oldPrefix, StringComparison.Ordinal))
                            parameter.source = newPrefix + parameter.source.Substring(oldPrefix.Length);
                        driver.parameters[index] = parameter;
                    }
                }
            }

            Core.Cleany(stateMachine);
            Core.Cleany(controller);
            Core.Cleany(expressionParameters);
        }

        public static void Delete(AnimatorController controller, VRCExpressionParameters expressionParameters,
            string presetName)
        {
            var layer = controller.layers.First(candidate => candidate.name == LayerName);
            var stateMachine = layer.stateMachine;
            var presetStateNames = new HashSet<string>(GetPresetStateNames(presetName), StringComparer.Ordinal);
            var presetStates = stateMachine.states
                .Where(child => child.state != null && presetStateNames.Contains(child.state.name))
                .Select(child => child.state)
                .ToArray();

            Undo.RecordObjects(new UnityEngine.Object[] { controller, expressionParameters, stateMachine },
                $"Delete Saveable Preset: {presetName}");
            foreach (var state in presetStates)
            {
                RemoveTransitionsToState(stateMachine, state);
                stateMachine.RemoveState(state);
            }

            var parameterPrefix = $"{ParameterPrefix}/{presetName}/";
            for (var index = controller.parameters.Length - 1; index >= 0; index--)
            {
                if (controller.parameters[index].name.StartsWith(parameterPrefix, StringComparison.Ordinal))
                    controller.RemoveParameter(index);
            }
            if (expressionParameters.parameters != null)
            {
                expressionParameters.parameters = expressionParameters.parameters
                    .Where(parameter => parameter == null ||
                                        !parameter.name.StartsWith(parameterPrefix, StringComparison.Ordinal))
                    .ToArray();
            }

            Core.CleanObjects(new UnityEngine.Object[] { controller, expressionParameters, stateMachine });
        }

        private static AnimatorControllerLayer GetOrCreateLayer(AnimatorController controller)
        {
            var existingLayer = controller.layers.FirstOrDefault(layer => layer.name == LayerName);
            if (existingLayer != null)
                return existingLayer;

            var stateMachine = new AnimatorStateMachine
            {
                name = LayerName,
                hideFlags = HideFlags.HideInHierarchy
            };
            var controllerPath = AssetDatabase.GetAssetPath(controller);
            AssetDatabase.AddObjectToAsset(stateMachine, controllerPath);

            var layer = new AnimatorControllerLayer
            {
                name = LayerName,
                defaultWeight = 1f,
                blendingMode = AnimatorLayerBlendingMode.Override,
                stateMachine = stateMachine
            };
            controller.AddLayer(layer);
            var idleState = stateMachine.AddState("Idle");
            stateMachine.defaultState = idleState;
            return controller.layers.First(candidate => candidate.name == LayerName);
        }

        private static AnimatorState GetState(AnimatorController controller, string stateName)
        {
            var layer = controller.layers.FirstOrDefault(candidate => candidate.name == LayerName);
            return layer == null || layer.stateMachine == null
                ? null
                : layer.stateMachine.states
                    .Select(child => child.state)
                    .FirstOrDefault(state => state != null && state.name == stateName);
        }

        private static IEnumerable<string> GetPresetStateNames(string presetName)
        {
            return new[]
            {
                $"{presetName} - Load",
                $"{presetName} - Load (Not Saved)",
                $"{presetName} - Save",
                $"{presetName} - Reset"
            };
        }

        private static void RemoveTransitionsToState(AnimatorStateMachine stateMachine, AnimatorState targetState)
        {
            foreach (var childState in stateMachine.states)
            {
                if (!childState.state)
                    continue;

                foreach (var transition in childState.state.transitions
                             .Where(candidate => candidate.destinationState == targetState).ToArray())
                    childState.state.RemoveTransition(transition);
            }

            foreach (var transition in stateMachine.anyStateTransitions
                         .Where(candidate => candidate.destinationState == targetState).ToArray())
                stateMachine.RemoveAnyStateTransition(transition);

            foreach (var transition in stateMachine.entryTransitions
                         .Where(candidate => candidate.destinationState == targetState).ToArray())
                stateMachine.RemoveEntryTransition(transition);
        }

        private static VRCAvatarParameterDriver GetDriver(AnimatorState state)
        {
            return state.behaviours.OfType<VRCAvatarParameterDriver>().First();
        }

        private static void RewriteLoadBehavior(VRCAvatarParameterDriver driver, IEnumerable<string> sourceNames,
            string baseParameter)
        {
            Undo.RecordObject(driver, "Update Saveable Preset Load Parameters");
            driver.parameters.Clear();
            foreach (var sourceName in sourceNames)
            {
                driver.parameters.Add(new VRC_AvatarParameterDriver.Parameter
                {
                    type = VRC_AvatarParameterDriver.ChangeType.Copy,
                    source = $"{baseParameter}/{sourceName}",
                    name = sourceName
                });
            }
            AddDriverSet(driver, $"{baseParameter}/Load", 0f);
        }

        private static void RewriteTriggerResetBehavior(VRCAvatarParameterDriver driver, string baseParameter,
            string triggerName)
        {
            Undo.RecordObject(driver, "Update Saveable Preset Load Trigger");
            driver.parameters.Clear();
            AddDriverSet(driver, $"{baseParameter}/{triggerName}", 0f);
        }

        private static void RewriteSaveBehavior(VRCAvatarParameterDriver driver, IEnumerable<string> sourceNames,
            string baseParameter)
        {
            Undo.RecordObject(driver, "Update Saveable Preset Save Parameters");
            driver.parameters.Clear();
            foreach (var sourceName in sourceNames)
            {
                driver.parameters.Add(new VRC_AvatarParameterDriver.Parameter
                {
                    type = VRC_AvatarParameterDriver.ChangeType.Copy,
                    source = sourceName,
                    name = $"{baseParameter}/{sourceName}"
                });
            }
            AddDriverSet(driver, $"{baseParameter}/Has Saved", 1f);
            AddDriverSet(driver, $"{baseParameter}/Save", 0f);
        }

        private static void RewriteResetBehavior(VRCAvatarParameterDriver driver, IEnumerable<string> sourceNames,
            string baseParameter)
        {
            Undo.RecordObject(driver, "Update Saveable Preset Reset Parameters");
            driver.parameters.Clear();
            foreach (var sourceName in sourceNames)
            {
                driver.parameters.Add(new VRC_AvatarParameterDriver.Parameter
                {
                    type = VRC_AvatarParameterDriver.ChangeType.Set,
                    name = $"{baseParameter}/{sourceName}",
                    value = 0f
                });
            }
            AddDriverSet(driver, $"{baseParameter}/Has Saved", 0f);
            AddDriverSet(driver, $"{baseParameter}/Reset", 0f);
        }

        private static void CreatePresetStates(AnimatorController controller, AnimatorStateMachine stateMachine,
            VRCExpressionParameters expressionParameters, string presetName, List<string> sourceNames)
        {
            var baseParameter = $"{ParameterPrefix}/{presetName}";
            AddBoolParameter(controller, expressionParameters, $"{baseParameter}/Load", false, false);
            AddBoolParameter(controller, expressionParameters, $"{baseParameter}/Save", false, false);
            AddBoolParameter(controller, expressionParameters, $"{baseParameter}/Reset", false, false);
            AddBoolParameter(controller, expressionParameters, $"{baseParameter}/Has Saved", false, true);

            var idleState = stateMachine.defaultState;
            var loadState = stateMachine.AddState($"{presetName} - Load");
            var loadNotSavedState = stateMachine.AddState($"{presetName} - Load (Not Saved)");
            var saveState = stateMachine.AddState($"{presetName} - Save");
            var resetState = stateMachine.AddState($"{presetName} - Reset");

            foreach (var sourceName in sourceNames)
                AddFloatParameter(controller, expressionParameters, $"{baseParameter}/{sourceName}");

            AddTriggerTransition(controller, idleState, loadState, $"{baseParameter}/Load", true,
                $"{baseParameter}/Has Saved", true);
            AddTriggerTransition(controller, idleState, loadNotSavedState, $"{baseParameter}/Load", true,
                $"{baseParameter}/Has Saved", false);
            AddTriggerTransition(controller, idleState, saveState, $"{baseParameter}/Save", true);
            AddTriggerTransition(controller, idleState, resetState, $"{baseParameter}/Reset", true);

            AddExitTransition(loadState, $"{baseParameter}/Load");
            AddExitTransition(loadNotSavedState, $"{baseParameter}/Load");
            AddExitTransition(saveState, $"{baseParameter}/Save");
            AddExitTransition(resetState, $"{baseParameter}/Reset");

            AddLoadBehavior(loadState, sourceNames, baseParameter);
            AddTriggerResetBehavior(loadNotSavedState, baseParameter, "Load");
            AddSaveBehavior(saveState, sourceNames, baseParameter);
            AddResetBehavior(resetState, sourceNames, baseParameter);
        }

        private static void AddTriggerTransition(AnimatorController controller, AnimatorState source,
            AnimatorState destination, string triggerParameter, bool triggerValue, string stateParameter = null,
            bool stateValue = false)
        {
            var conditions = new List<AnimatorCondition>
            {
                CreateCondition(triggerParameter, triggerValue)
            };
            if (stateParameter != null)
                conditions.Add(CreateCondition(stateParameter, stateValue));

            var transition = new AnimatorStateTransition
            {
                destinationState = destination,
                conditions = conditions.ToArray(),
                duration = 0f,
                exitTime = 0f,
                hasExitTime = false,
                hasFixedDuration = true,
                interruptionSource = TransitionInterruptionSource.None,
                hideFlags = HideFlags.HideInHierarchy
            };
            AssetDatabase.AddObjectToAsset(transition, controller);
            source.AddTransition(transition);
        }

        private static AnimatorCondition CreateCondition(string parameterName, bool value)
        {
            return new AnimatorCondition
            {
                parameter = parameterName,
                mode = value ? AnimatorConditionMode.If : AnimatorConditionMode.IfNot,
                threshold = 1f
            };
        }

        private static void AddExitTransition(AnimatorState state, string triggerParameter)
        {
            var transition = state.AddExitTransition(true);
            transition.conditions = new[] { CreateCondition(triggerParameter, false) };
            transition.exitTime = 0f;
            transition.hasExitTime = false;
            transition.hasFixedDuration = true;
            transition.duration = 0f;
            transition.interruptionSource = TransitionInterruptionSource.None;
        }

        private static void AddLoadBehavior(AnimatorState state, IEnumerable<string> sourceNames, string baseParameter)
        {
            var driver = state.AddStateMachineBehaviour<VRCAvatarParameterDriver>();
            driver.localOnly = true;
            foreach (var sourceName in sourceNames)
            {
                driver.parameters.Add(new VRC_AvatarParameterDriver.Parameter
                {
                    type = VRC_AvatarParameterDriver.ChangeType.Copy,
                    source = $"{baseParameter}/{sourceName}",
                    name = sourceName
                });
            }

            AddDriverSet(driver, $"{baseParameter}/Load", 0f);
        }

        private static void AddTriggerResetBehavior(AnimatorState state, string baseParameter, string triggerName)
        {
            var driver = state.AddStateMachineBehaviour<VRCAvatarParameterDriver>();
            driver.localOnly = true;
            AddDriverSet(driver, $"{baseParameter}/{triggerName}", 0f);
        }

        private static void AddSaveBehavior(AnimatorState state, IEnumerable<string> sourceNames, string baseParameter)
        {
            var driver = state.AddStateMachineBehaviour<VRCAvatarParameterDriver>();
            driver.localOnly = true;
            foreach (var sourceName in sourceNames)
            {
                driver.parameters.Add(new VRC_AvatarParameterDriver.Parameter
                {
                    type = VRC_AvatarParameterDriver.ChangeType.Copy,
                    source = sourceName,
                    name = $"{baseParameter}/{sourceName}"
                });
            }

            AddDriverSet(driver, $"{baseParameter}/Has Saved", 1f);
            AddDriverSet(driver, $"{baseParameter}/Save", 0f);
        }

        private static void AddResetBehavior(AnimatorState state, IEnumerable<string> sourceNames, string baseParameter)
        {
            var driver = state.AddStateMachineBehaviour<VRCAvatarParameterDriver>();
            driver.localOnly = true;
            foreach (var sourceName in sourceNames)
            {
                driver.parameters.Add(new VRC_AvatarParameterDriver.Parameter
                {
                    type = VRC_AvatarParameterDriver.ChangeType.Set,
                    name = $"{baseParameter}/{sourceName}",
                    value = 0f
                });
            }

            AddDriverSet(driver, $"{baseParameter}/Has Saved", 0f);
            AddDriverSet(driver, $"{baseParameter}/Reset", 0f);
        }

        private static void AddDriverSet(VRCAvatarParameterDriver driver, string parameterName, float value)
        {
            driver.parameters.Add(new VRC_AvatarParameterDriver.Parameter
            {
                type = VRC_AvatarParameterDriver.ChangeType.Set,
                name = parameterName,
                value = value
            });
        }

        private static void AddBoolParameter(AnimatorController controller,
            VRCExpressionParameters expressionParameters, string parameterName, bool defaultValue, bool saved)
        {
            controller.AddParameter(new AnimatorControllerParameter
            {
                name = parameterName,
                type = AnimatorControllerParameterType.Bool,
                defaultBool = defaultValue
            });
            AddExpressionParameter(expressionParameters, parameterName, VRCExpressionParameters.ValueType.Bool,
                defaultValue ? 1f : 0f, saved);
        }

        private static void AddFloatParameter(AnimatorController controller,
            VRCExpressionParameters expressionParameters, string parameterName)
        {
            controller.AddParameter(new AnimatorControllerParameter
            {
                name = parameterName,
                type = AnimatorControllerParameterType.Float,
                defaultFloat = 0f
            });
            AddExpressionParameter(expressionParameters, parameterName, VRCExpressionParameters.ValueType.Float, 0f,
                true);
        }

        private static void AddExpressionParameter(VRCExpressionParameters expressionParameters, string parameterName,
            VRCExpressionParameters.ValueType valueType, float defaultValue, bool saved)
        {
            var parameters = expressionParameters.parameters?.ToList() ??
                             new List<VRCExpressionParameters.Parameter>();
            parameters.Add(new VRCExpressionParameters.Parameter
            {
                name = parameterName,
                valueType = valueType,
                defaultValue = defaultValue,
                saved = saved,
                networkSynced = false
            });
            expressionParameters.parameters = parameters.ToArray();
        }

        private static AnimatorControllerParameter CreateControllerParameter(string parameterName,
            VRCExpressionParameters.ValueType valueType)
        {
            return new AnimatorControllerParameter
            {
                name = parameterName,
                type = GetAnimatorParameterType(valueType)
            };
        }

        private static bool IsSupportedParameterType(VRCExpressionParameters.ValueType valueType)
        {
            return valueType == VRCExpressionParameters.ValueType.Bool ||
                   valueType == VRCExpressionParameters.ValueType.Int ||
                   valueType == VRCExpressionParameters.ValueType.Float;
        }

        private static AnimatorControllerParameterType GetAnimatorParameterType(
            VRCExpressionParameters.ValueType valueType)
        {
            switch (valueType)
            {
                case VRCExpressionParameters.ValueType.Bool:
                    return AnimatorControllerParameterType.Bool;
                case VRCExpressionParameters.ValueType.Int:
                    return AnimatorControllerParameterType.Int;
                case VRCExpressionParameters.ValueType.Float:
                    return AnimatorControllerParameterType.Float;
                default:
                    throw new ArgumentOutOfRangeException(nameof(valueType), valueType, "Unsupported parameter type.");
            }
        }
    }
}
