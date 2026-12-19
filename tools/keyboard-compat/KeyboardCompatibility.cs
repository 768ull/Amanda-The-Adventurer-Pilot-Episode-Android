using TMPro;
using UnityEngine;

namespace Amanda.AndroidCompatibility;

/// <summary>
/// Keeps Unity 6 TMP input stable with an attached Android hardware keyboard.
/// Does not touch gameplay, Rewired, scene objects, or virtual controls.
/// </summary>
public static class KeyboardCompatibility
{
    private const int KeyboardNoKeys = 1;
    private const float CacheDurationSeconds = 0.75f;

    private static float lastCheckTime = float.NegativeInfinity;
    private static bool cachedHardwareKeyboard;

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
            return false;
        }
#else
        return false;
#endif
    }
}

/// <summary>
/// Explicitly opens the game's original confirmation window from MainPauseScreen.QuitButton.
/// The game-provided Application.Quit callback is passed through unchanged.
/// </summary>
public static class QuitConfirmationCompatibility
{
    private static readonly System.Collections.Generic.HashSet<int> WiredButtons = new();

    public static void ShowQuitConfirmation()
    {
        try
        {
            var confirmationType = FindLoadedType("ConfirmationWindow");
            if (confirmationType == null)
            {
                Debug.LogError("Quit confirmation: ConfirmationWindow type was not found.");
                return;
            }

            var methods = confirmationType.GetMethods(
                System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.Static |
                System.Reflection.BindingFlags.Public |
                System.Reflection.BindingFlags.NonPublic);

            System.Reflection.MethodInfo? openMethod = null;
            foreach (var method in methods)
            {
                if (method.Name != "OpenConfirmationWindow")
                    continue;

                var parameters = method.GetParameters();
                if (parameters.Length == 2 &&
                    parameters[0].ParameterType == typeof(string) &&
                    typeof(System.Delegate).IsAssignableFrom(parameters[1].ParameterType))
                {
                    openMethod = method;
                    break;
                }
            }

            if (openMethod == null)
            {
                Debug.LogError("Quit confirmation: original OpenConfirmationWindow(string, delegate) method was not found.");
                return;
            }

            var quitMethod = typeof(Application).GetMethod(
                "Quit",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static,
                binder: null,
                types: System.Type.EmptyTypes,
                modifiers: null);

            if (quitMethod == null)
            {
                Debug.LogError("Quit confirmation: Application.Quit() method was not found.");
                return;
            }

            var callbackType = openMethod.GetParameters()[1].ParameterType;
            var quitCallback = System.Delegate.CreateDelegate(callbackType, quitMethod);

            UnityEngine.Component? window = FindSceneConfirmationWindow(confirmationType);
            object? target = openMethod.IsStatic ? null : window;

            if (!openMethod.IsStatic && target == null)
            {
                Debug.LogError("Quit confirmation: no scene instance of ConfirmationWindow was found.");
                return;
            }

            openMethod.Invoke(target, new object?[]
            {
                "Are you sure you want to quit?",
                quitCallback
            });

            Debug.Log("Quit confirmation: original confirmation window opened from QuitButton.");

            if (window != null)
                BindNoButton(window);
        }
        catch (System.Exception exception)
        {
            Debug.LogException(exception);
        }
    }

    private static UnityEngine.Component? FindSceneConfirmationWindow(System.Type confirmationType)
    {
        var objects = Resources.FindObjectsOfTypeAll(confirmationType);
        UnityEngine.Component? fallback = null;

        foreach (var item in objects)
        {
            var component = item as UnityEngine.Component;
            if (component == null || component.gameObject == null)
                continue;

            // Prefer an active runtime object. If the dialog root is inactive,
            // retain an object that actually contains the confirmation buttons.
            if (component.gameObject.activeInHierarchy)
                return component;

            if (fallback == null &&
                component.GetComponentsInChildren<UnityEngine.UI.Button>(true).Length >= 2)
                fallback = component;
        }

        return fallback;
    }

    public static void BindNoButton(UnityEngine.Component confirmationWindow)
    {
        if (confirmationWindow == null)
            return;

        try
        {
            var buttons = confirmationWindow.GetComponentsInChildren<UnityEngine.UI.Button>(true);
            if (buttons == null || buttons.Length == 0)
            {
                Debug.LogWarning("Quit confirmation: no Unity UI Button components were found.", confirmationWindow);
                return;
            }

            var yesButton = FindButtonByLabelOrName(confirmationWindow, buttons, "yes");
            var noButton = FindButtonByLabelOrName(confirmationWindow, buttons, "no");

            // Text may be a sibling of its Button. If labels are unavailable,
            // the two controls are ordered visually from left to right.
            if (buttons.Length == 2)
            {
                var ordered = buttons
                    .OrderBy(button => button == null ? float.MaxValue : button.transform.position.x)
                    .ToArray();

                if (yesButton == null)
                    yesButton = ordered[0];

                if (noButton == null)
                    noButton = ordered[1] == yesButton ? ordered[0] : ordered[1];
            }

            if (noButton == null && buttons.Length == 2 && yesButton != null)
                noButton = buttons[0] == yesButton ? buttons[1] : buttons[0];

            if (yesButton == null || noButton == null || yesButton == noButton)
            {
                Debug.LogWarning(
                    "Quit confirmation: could not identify separate Yes and No controls. Button count=" +
                    buttons.Length + "; no handlers were modified.",
                    confirmationWindow);
                return;
            }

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
                    Debug.LogWarning(
                        "Quit confirmation: original CloseConfirmationWindowButton method was not found.",
                        confirmationWindow);
                    return;
                }

                closeMethod.Invoke(confirmationWindow, null);
            });

            Debug.Log("Quit confirmation: No now calls the original CloseConfirmationWindowButton.", noButton);
        }
        catch (System.Exception exception)
        {
            Debug.LogException(exception, confirmationWindow);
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

            foreach (var label in button.GetComponentsInChildren<TMP_Text>(true))
            {
                if (label != null && Normalize(label.text) == expected)
                    return button;
            }

            foreach (var label in button.GetComponentsInChildren<UnityEngine.UI.Text>(true))
            {
                if (label != null && Normalize(label.text) == expected)
                    return button;
            }
        }

        var tmpLabels = root.GetComponentsInChildren<TMP_Text>(true);
        foreach (var label in tmpLabels)
        {
            if (label == null || Normalize(label.text) != expected)
                continue;

            var match = FindSiblingButton(label.transform, buttons);
            if (match != null)
                return match;
        }

        var legacyLabels = root.GetComponentsInChildren<UnityEngine.UI.Text>(true);
        foreach (var label in legacyLabels)
        {
            if (label == null || Normalize(label.text) != expected)
                continue;

            var match = FindSiblingButton(label.transform, buttons);
            if (match != null)
                return match;
        }

        return null;
    }

    private static UnityEngine.UI.Button? FindSiblingButton(
        Transform labelTransform,
        UnityEngine.UI.Button[] buttons)
    {
        for (var current = labelTransform; current != null; current = current.parent)
        {
            var ownButton = current.GetComponent<UnityEngine.UI.Button>();
            if (ownButton != null && System.Array.IndexOf(buttons, ownButton) >= 0)
                return ownButton;

            var siblings = buttons
                .Where(button => button != null && button.transform.parent == current.parent)
                .OrderBy(button => System.Math.Abs(button.transform.position.x - labelTransform.position.x))
                .ToArray();

            if (siblings.Length > 0)
                return siblings[0];
        }

        return null;
    }

    private static System.Type? FindLoadedType(string fullName)
    {
        var type = System.Type.GetType(fullName + ", Assembly-CSharp", false);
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

    private static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        return new string(value.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
    }
}
