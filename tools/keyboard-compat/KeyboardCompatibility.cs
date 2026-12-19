using TMPro;
using UnityEngine;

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
/// Repairs only the explicit No button in the quit confirmation.
/// It deliberately refuses ambiguous matches so gameplay and pause controls
/// outside the Yes/No dialog can never receive the dialog-close listener.
/// </summary>
public static class QuitConfirmationCompatibility
{
    private static readonly System.Collections.Generic.HashSet<int> WiredButtons = new();

    public static void BindNoButton(UnityEngine.Component confirmationWindow)
    {
        if (confirmationWindow == null)
            return;

        // This runs after the game's original OpenConfirmationWindow method has
        // populated its message and activated the actual ConfirmationWindow.
        // Keep every failure isolated so the original prompt remains visible.
        try
        {
            var buttons = confirmationWindow.GetComponentsInChildren<UnityEngine.UI.Button>(true);
            if (buttons == null || buttons.Length == 0)
                return;

            UnityEngine.UI.Button? yesButton = null;
            UnityEngine.UI.Button? noButton = null;
            int yesMatches = 0;
            int noMatches = 0;

            foreach (var button in buttons)
            {
                if (button == null)
                    continue;

                if (IsNamedOrLabeled(button, "yes"))
                {
                    yesButton = button;
                    yesMatches++;
                }

                if (IsNamedOrLabeled(button, "no"))
                {
                    noButton = button;
                    noMatches++;
                }
            }

            // Do not guess based on button order, total button count, Cancel
            // names, or unrelated controls. Only wire one unambiguous Yes/No pair.
            if (yesMatches != 1 || noMatches != 1 ||
                yesButton == null || noButton == null || yesButton == noButton)
            {
                UnityEngine.Debug.LogWarning(
                    "Quit confirmation: a unique Yes/No button pair was not found; no UI controls were modified.",
                    confirmationWindow);
                return;
            }

            Bind(noButton, confirmationWindow);
        }
        catch (System.Exception exception)
        {
            // A compatibility lookup must never break the game's original
            // confirmation text, visibility, pause state, or touch controls.
            UnityEngine.Debug.LogException(exception, confirmationWindow);
        }
    }

    private static void Bind(
        UnityEngine.UI.Button button,
        UnityEngine.Component confirmationWindow)
    {
        if (button == null || !WiredButtons.Add(button.GetInstanceID()))
            return;

        button.onClick.AddListener(() =>
        {
            // Close only the confirmation panel. Do not resume the game,
            // hide PauseMenu, or alter any virtual-control state.
            if (confirmationWindow != null)
                confirmationWindow.gameObject.SetActive(false);
        });
    }

    private static bool IsNamedOrLabeled(
        UnityEngine.UI.Button button,
        string expected)
    {
        if (button == null)
            return false;

        string objectName = Normalize(button.gameObject.name);
        if (Matches(objectName, expected))
            return true;

        var tmpLabels = button.GetComponentsInChildren<TMPro.TMP_Text>(true);
        foreach (var label in tmpLabels)
        {
            if (label != null &&
                string.Equals(label.text?.Trim(), expected, System.StringComparison.OrdinalIgnoreCase))
                return true;
        }

        var legacyLabels = button.GetComponentsInChildren<UnityEngine.UI.Text>(true);
        foreach (var label in legacyLabels)
        {
            if (label != null &&
                string.Equals(label.text?.Trim(), expected, System.StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        var chars = value.Where(char.IsLetterOrDigit).ToArray();
        return new string(chars).ToLowerInvariant();
    }

    private static bool Matches(string normalized, string expected)
    {
        if (expected == "yes")
            return normalized == "yes" || normalized.StartsWith("yesbutton") || normalized.EndsWith("yes");

        if (expected == "no")
            return normalized == "no" || normalized.StartsWith("nobutton") || normalized.EndsWith("no");

        return false;
    }
}
