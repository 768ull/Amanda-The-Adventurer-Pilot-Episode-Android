using TMPro;
using UnityEngine;
using UnityEngine.Events;

namespace Amanda.AndroidCompatibility;

/// <summary>
/// Keeps Unity 6 TMP input stable with an attached Android hardware keyboard.
/// The soft keyboard remains available when no physical keyboard is present.
/// </summary>
public static class KeyboardCompatibility
{
    private const int KeyboardNoKeys = 1;
    private const float CacheDurationSeconds = 0.75f;

    private static float lastCheckTime = float.NegativeInfinity;
    private static bool cachedHardwareKeyboard;

    /// <summary>
    /// Called from TypingInput.Update while the game is waiting for typed input.
    /// Device discovery is cached, while focus is only restored when actually lost.
    /// </summary>
    public static void Refresh(TMP_InputField inputField)
    {
        if (inputField == null || !inputField.isActiveAndEnabled)
            return;

        float now = Time.unscaledTime;
        if (now - lastCheckTime >= CacheDurationSeconds)
        {
            cachedHardwareKeyboard = HasPhysicalKeyboard();
            lastCheckTime = now;
        }

        if (inputField.shouldHideSoftKeyboard != cachedHardwareKeyboard)
            inputField.shouldHideSoftKeyboard = cachedHardwareKeyboard;

        // Never re-select/reactivate a focused field on every frame. Reacquire it
        // only after Unity/TMP actually reports that focus was lost.
        if (!inputField.isFocused)
        {
            inputField.Select();
            inputField.ActivateInputField();
            inputField.caretPosition = inputField.text.Length;
        }
    }

    private static bool HasPhysicalKeyboard()
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        try
        {
            // Android Configuration.keyboard is NOKEYS (1) when no physical
            // keyboard is attached; QWERTY / 12-key values indicate hardware.
            using var unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
            using var activity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity");
            if (activity == null)
                return false;

            using var resources = activity.Call<AndroidJavaObject>("getResources");
            if (resources == null)
                return false;

            using var configuration = resources.Call<AndroidJavaObject>("getConfiguration");
            if (configuration == null)
                return false;

            return configuration.Get<int>("keyboard") != KeyboardNoKeys;
        }
        catch (System.Exception)
        {
            // A failed Android query must not prevent normal touchscreen typing.
            return false;
        }
#else
        return false;
#endif
    }
}


/// <summary>
/// Keeps the Rewired touch controls visible but stops them from feeding gameplay
/// input while the pause menu is open. These are the actual Rewired.Core control
/// types used by Amanda's serialized mobile scene.
/// </summary>
public static class PausedVirtualControlsCompatibility
{
    private sealed class SavedControlState
    {
        public readonly UnityEngine.Behaviour Component;
        public readonly bool WasEnabled;

        public SavedControlState(UnityEngine.Behaviour component)
        {
            Component = component;
            WasEnabled = component.enabled;
        }
    }

    private static readonly System.Collections.Generic.Dictionary<int, SavedControlState> PreviousEnabledStates = new();
    private static readonly string[] TouchControlTypeNames =
    {
        "Rewired.ComponentControls.TouchButton",
        "Rewired.ComponentControls.TouchJoystick",
        "Rewired.ComponentControls.TouchPad"
    };

    private static bool controlsPaused;

    public static void SetPaused(bool paused)
    {
        if (controlsPaused == paused)
            return;

        if (paused)
        {
            controlsPaused = true;
            PreviousEnabledStates.Clear();

            foreach (var behaviour in FindTouchControls())
            {
                if (behaviour == null || behaviour.gameObject == null)
                    continue;

                int instanceId = behaviour.GetInstanceID();
                if (PreviousEnabledStates.ContainsKey(instanceId))
                    continue;

                var state = new SavedControlState(behaviour);
                PreviousEnabledStates.Add(instanceId, state);

                if (!state.WasEnabled)
                    continue;

                // Release any held virtual input before disabling the control.
                // This prevents a joystick/button from remaining stuck after pause.
                ResetControlValue(behaviour);
                behaviour.enabled = false;
            }

            UnityEngine.Debug.Log(
                "Amanda pause compatibility: disabled " +
                PreviousEnabledStates.Count +
                " Rewired touch controls; exact enabled states saved.");
            return;
        }

        // Restore the exact components captured on pause, then clear residual
        // values once more so no held touch leaks into resumed gameplay.
        foreach (var state in PreviousEnabledStates.Values)
        {
            var behaviour = state.Component;
            if (behaviour == null)
                continue;

            behaviour.enabled = state.WasEnabled;
            if (state.WasEnabled)
                ResetControlValue(behaviour);
        }

        int restored = PreviousEnabledStates.Count;
        PreviousEnabledStates.Clear();
        controlsPaused = false;

        UnityEngine.Debug.Log(
            "Amanda pause compatibility: restored " +
            restored +
            " Rewired touch controls to their original enabled states.");
    }

    private static void ResetControlValue(UnityEngine.Behaviour behaviour)
    {
        try
        {
            var flags =
                System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.Public |
                System.Reflection.BindingFlags.NonPublic;

            var clearValue = behaviour.GetType().GetMethod(
                "ClearValue",
                flags,
                binder: null,
                types: System.Type.EmptyTypes,
                modifiers: null);

            if (clearValue != null)
            {
                clearValue.Invoke(behaviour, null);
                return;
            }

            // Rewired TouchButton exposes SetRawValue(float), while its joystick
            // and touch-pad controls expose ClearValue().
            var setRawValue = behaviour.GetType().GetMethod(
                "SetRawValue",
                flags,
                binder: null,
                types: new[] { typeof(float) },
                modifiers: null);

            setRawValue?.Invoke(behaviour, new object[] { 0f });
        }
        catch (System.Exception exception)
        {
            UnityEngine.Debug.LogException(exception, behaviour);
        }
    }

    private static System.Collections.Generic.IEnumerable<UnityEngine.Behaviour> FindTouchControls()
    {
        foreach (string typeName in TouchControlTypeNames)
        {
            System.Type? componentType = FindLoadedType(typeName);
            if (componentType == null)
            {
                UnityEngine.Debug.LogWarning(
                    "Amanda pause compatibility: Rewired touch type not found: " + typeName);
                continue;
            }

            UnityEngine.Object[] objects;
            try
            {
                objects = UnityEngine.Resources.FindObjectsOfTypeAll(componentType);
            }
            catch (System.Exception exception)
            {
                UnityEngine.Debug.LogException(exception);
                continue;
            }

            foreach (var item in objects)
            {
                var behaviour = item as UnityEngine.Behaviour;
                if (behaviour == null || behaviour.gameObject == null)
                    continue;

                // Exclude prefab/assets returned by FindObjectsOfTypeAll.
                if (string.IsNullOrEmpty(behaviour.gameObject.scene.name))
                    continue;

                yield return behaviour;
            }
        }
    }

    private static System.Type? FindLoadedType(string fullName)
    {
        var type = System.Type.GetType(fullName + ", Rewired_Core", false);
        if (type != null)
            return type;

        foreach (var assembly in System.AppDomain.CurrentDomain.GetAssemblies())
        {
            type = assembly.GetType(fullName, false);
            if (type != null)
                return type;
        }

        return null;
    }
}

/// <summary>
/// Binds the real on-screen Rewired "Pause Button" to the game's own PauseGame
/// method. The mobile scene uses Rewired.ComponentControls.TouchButton, not the
/// Rewired demo TouchButtonExample type or a UnityEngine.UI.Button.
/// </summary>
public static class PauseButtonCompatibility
{
    private sealed class BoundPauseButton
    {
        public readonly UnityEngine.Component Component;
        public readonly System.Reflection.EventInfo Event;
        public readonly UnityAction Handler;

        public BoundPauseButton(
            UnityEngine.Component component,
            System.Reflection.EventInfo eventInfo,
            UnityAction handler)
        {
            Component = component;
            Event = eventInfo;
            Handler = handler;
        }
    }

    private static readonly System.Collections.Generic.List<BoundPauseButton> Bindings = new();

    public static void Bind(UnityEngine.Component menuManager)
    {
        if (menuManager == null)
            return;

        var touchButtonType = FindLoadedType("Rewired.ComponentControls.TouchButton");
        if (touchButtonType == null)
        {
            UnityEngine.Debug.LogError("Amanda pause button: Rewired.ComponentControls.TouchButton was not loaded.");
            return;
        }

        UnityEngine.Object[] objects;
        try
        {
            objects = UnityEngine.Resources.FindObjectsOfTypeAll(touchButtonType);
        }
        catch (System.Exception exception)
        {
            UnityEngine.Debug.LogException(exception, menuManager);
            return;
        }

        bool found = false;
        foreach (var item in objects)
        {
            var component = item as UnityEngine.Component;
            if (component == null || component.gameObject == null)
                continue;

            if (component.gameObject.name != "Pause Button" ||
                !!string.IsNullOrEmpty(component.gameObject.scene.name))
                continue;

            found = true;
            PruneDestroyedBindings();

            bool alreadyBound = false;
            foreach (var binding in Bindings)
            {
                if (binding.Component == component)
                {
                    alreadyBound = true;
                    break;
                }
            }

            if (alreadyBound)
                continue;

            var eventInfo = touchButtonType.GetEvent(
                "ButtonDownEvent",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public);

            if (eventInfo == null || eventInfo.EventHandlerType != typeof(UnityAction))
            {
                UnityEngine.Debug.LogError(
                    "Amanda pause button: ButtonDownEvent was not found or has an unexpected delegate type.",
                    component);
                continue;
            }

            UnityAction handler = () => OpenPauseMenu(menuManager);
            try
            {
                eventInfo.AddEventHandler(component, handler);
                Bindings.Add(new BoundPauseButton(component, eventInfo, handler));
                UnityEngine.Debug.Log(
                    "Amanda pause button: connected Pause Button.ButtonDownEvent directly to MenuManager.PauseGame(true).",
                    component);
            }
            catch (System.Exception exception)
            {
                UnityEngine.Debug.LogException(exception, component);
            }
        }

        if (!found)
        {
            UnityEngine.Debug.LogError(
                "Amanda pause button: scene object 'Pause Button' was not found.");
        }
    }

    private static void OpenPauseMenu(UnityEngine.Component menuManager)
    {
        if (menuManager == null)
            return;

        try
        {
            var flags =
                System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.Public |
                System.Reflection.BindingFlags.NonPublic;

            var pausedProperty = menuManager.GetType().GetProperty("GameIsPaused", flags);
            if (pausedProperty != null && pausedProperty.GetValue(menuManager) is bool paused && paused)
                return;

            var pauseMethod = menuManager.GetType().GetMethod(
                "PauseGame",
                flags,
                binder: null,
                types: new[] { typeof(bool) },
                modifiers: null);

            if (pauseMethod == null)
            {
                UnityEngine.Debug.LogError(
                    "Amanda pause button: MenuManager.PauseGame(bool) was not found.",
                    menuManager);
                return;
            }

            // The on-screen control is an explicit pause command. Call the
            // game's own method directly so it does not depend on Rewired's
            // keyboard/action-map polling or the separate CanPause input gate.
            pauseMethod.Invoke(menuManager, new object[] { true });
        }
        catch (System.Exception exception)
        {
            UnityEngine.Debug.LogException(exception, menuManager);
        }
    }

    private static void PruneDestroyedBindings()
    {
        for (int i = Bindings.Count - 1; i >= 0; i--)
        {
            var binding = Bindings[i];
            if (binding.Component != null)
                continue;

            Bindings.RemoveAt(i);
        }
    }

    private static System.Type? FindLoadedType(string fullName)
    {
        var type = System.Type.GetType(fullName + ", Rewired_Core", false);
        if (type != null)
            return type;

        foreach (var assembly in System.AppDomain.CurrentDomain.GetAssemblies())
        {
            type = assembly.GetType(fullName, false);
            if (type != null)
                return type;
        }

        return null;
    }
}

/// <summary>
/// Adds the original ConfirmationWindow.CloseConfirmationWindowButton method
/// to the actual No control, without replacing the original Yes action.
/// </summary>
public static class QuitConfirmationCompatibility
{
    private static readonly System.Collections.Generic.HashSet<int> WiredButtons = new();

    public static void BindNoButton(UnityEngine.Component confirmationWindow)
    {
        if (confirmationWindow == null)
            return;

        try
        {
            var buttons = confirmationWindow.GetComponentsInChildren<UnityEngine.UI.Button>(true);
            if (buttons == null || buttons.Length == 0)
            {
                UnityEngine.Debug.LogWarning("Quit confirmation: no Unity UI Button components were found.", confirmationWindow);
                return;
            }

            UnityEngine.UI.Button? yesButton = FindButtonByLabelOrName(confirmationWindow, buttons, "yes");
            UnityEngine.UI.Button? noButton = FindButtonByLabelOrName(confirmationWindow, buttons, "no");

            // Some Unity layouts place the No text beside (not inside) its Button.
            // If exactly two buttons exist and Yes is unambiguous, the other button
            // is the only safe No candidate.
            if (noButton == null && buttons.Length == 2 && yesButton != null)
                noButton = buttons[0] == yesButton ? buttons[1] : buttons[0];

            if (yesButton == null || noButton == null || yesButton == noButton)
            {
                UnityEngine.Debug.LogWarning(
                    "Quit confirmation: could not resolve one Yes and one No button. Button count=" +
                    buttons.Length + "; no button handlers were changed.",
                    confirmationWindow);
                return;
            }

            // The No control must be independently clickable; do not alter Yes.
            noButton.enabled = true;
            noButton.interactable = true;

            int id = noButton.GetInstanceID();
            if (!WiredButtons.Add(id))
                return;

            noButton.onClick.AddListener(() =>
            {
                if (confirmationWindow == null)
                    return;

                var closeMethod = confirmationWindow.GetType().GetMethod(
                    "CloseConfirmationWindowButton",
                    System.Reflection.BindingFlags.Instance |
                    System.Reflection.BindingFlags.Public |
                    System.Reflection.BindingFlags.NonPublic);
                if (closeMethod == null)
                {
                    UnityEngine.Debug.LogWarning(
                        "Quit confirmation: original CloseConfirmationWindowButton method was not found.",
                        confirmationWindow);
                    return;
                }

                closeMethod.Invoke(confirmationWindow, null);
            });

            UnityEngine.Debug.Log("Quit confirmation: wired No to the game's original CloseConfirmationWindowButton.", noButton);
        }
        catch (System.Exception exception)
        {
            UnityEngine.Debug.LogException(exception, confirmationWindow);
        }
    }

    private static UnityEngine.UI.Button? FindButtonByLabelOrName(
        UnityEngine.Component root,
        UnityEngine.UI.Button[] buttons,
        string expected)
    {
        foreach (var button in buttons)
        {
            if (button == null)
                continue;

            if (Normalize(button.gameObject.name) == expected ||
                Normalize(button.name) == expected)
                return button;

            var tmpLabels = button.GetComponentsInChildren<TMPro.TMP_Text>(true);
            foreach (var label in tmpLabels)
            {
                if (label != null && Normalize(label.text) == expected)
                    return button;
            }

            var legacyLabels = button.GetComponentsInChildren<UnityEngine.UI.Text>(true);
            foreach (var label in legacyLabels)
            {
                if (label != null && Normalize(label.text) == expected)
                    return button;
            }
        }

        // Text labels are occasionally siblings of their Button. Walk upward
        // from the matching label to find the nearest parent Button.
        var allTmp = root.GetComponentsInChildren<TMPro.TMP_Text>(true);
        foreach (var label in allTmp)
        {
            if (label == null || Normalize(label.text) != expected)
                continue;

            for (var current = label.transform; current != null; current = current.parent)
            {
                var candidate = current.GetComponent<UnityEngine.UI.Button>();
                if (candidate != null && System.Array.IndexOf(buttons, candidate) >= 0)
                    return candidate;
                if (current == root.transform)
                    break;
            }
        }

        var allLegacy = root.GetComponentsInChildren<UnityEngine.UI.Text>(true);
        foreach (var label in allLegacy)
        {
            if (label == null || Normalize(label.text) != expected)
                continue;

            for (var current = label.transform; current != null; current = current.parent)
            {
                var candidate = current.GetComponent<UnityEngine.UI.Button>();
                if (candidate != null && System.Array.IndexOf(buttons, candidate) >= 0)
                    return candidate;
                if (current == root.transform)
                    break;
            }
        }

        return null;
    }

    private static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        return new string(value.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
    }
}
