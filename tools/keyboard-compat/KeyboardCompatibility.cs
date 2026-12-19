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

        // Do not steal focus while the field is already active. Restore focus
        // only if Unity/TMP actually reports that it was lost.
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
            // A failed Android query must not prevent normal touchscreen typing.
            return false;
        }
#else
        return false;
#endif
    }
}

/// <summary>
/// Repairs only the No action in the original quit confirmation dialog.
/// The Yes action and all game input components remain owned by the game.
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

            var yesButton = FindButtonByLabelOrName(confirmationWindow, buttons, "yes");
            var noButton = FindButtonByLabelOrName(confirmationWindow, buttons, "no");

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

            var tmpLabels = button.GetComponentsInChildren<TMP_Text>(true);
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
        var allTmp = root.GetComponentsInChildren<TMP_Text>(true);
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
