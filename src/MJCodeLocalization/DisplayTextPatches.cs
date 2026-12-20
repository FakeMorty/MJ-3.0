using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace MJCodeLocalization
{
    // Applies Harmony prefixes to the Unity IMGUI entry points (GUILayout/GUI).
    // The prefixes only rewrite the text argument right before it is rendered;
    // they do not call into MechJeb, do not touch its state, and do not alter
    // any value that is compared, stored, or sent to the autopilot. The patch
    // set is installed once at game start; the rewrite itself runs only when
    // the game language is Russian, so other languages keep identical text.
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    internal sealed class DisplayTextPatches : MonoBehaviour
    {
        private const string HarmonyId = "unofficial.mjcode.localization.display";

        private static readonly string[] DisplayMethodNames =
        {
            "Label", "Button", "Toggle", "Box", "Window", "Toolbar", "SelectionGrid"
        };

        private Harmony harmony;

        private void Start()
        {
            try
            {
                harmony = new Harmony(HarmonyId);
                int patched = PatchType(typeof(GUI)) + PatchType(typeof(GUILayout));
                Debug.Log("[MJCodeLocalization] display text prefixes installed: " + patched);
            }
            catch (Exception e)
            {
                Debug.LogError("[MJCodeLocalization] patching failed: " + e);
                Disable();
            }
        }

        private void OnDestroy()
        {
            Disable();
        }

        private void Disable()
        {
            DisplayText.Enabled = false;
            if (harmony != null)
            {
                try { harmony.UnpatchAll(HarmonyId); }
                catch (Exception e) { Debug.LogWarning("[MJCodeLocalization] unpatch failed: " + e.Message); }
                harmony = null;
            }
        }

        private int PatchType(Type guiType)
        {
            int count = 0;
            foreach (MethodInfo method in guiType.GetMethods(BindingFlags.Public | BindingFlags.Static))
            {
                if (Array.IndexOf(DisplayMethodNames, method.Name) < 0) continue;
                HarmonyMethod prefix = PrefixFor(method);
                if (prefix == null) continue;
                try
                {
                    harmony.Patch(method, prefix: prefix);
                    count++;
                }
                catch (Exception e)
                {
                    // A Unity overload we do not recognise must not stop the rest.
                    Debug.LogWarning("[MJCodeLocalization] skipped " + guiType.Name + "." + method.Name +
                                     ": " + e.Message);
                }
            }
            return count;
        }

        private static HarmonyMethod PrefixFor(MethodInfo method)
        {
            foreach (ParameterInfo parameter in method.GetParameters())
            {
                if (parameter.Name == "text" && parameter.ParameterType == typeof(string))
                    return new HarmonyMethod(typeof(DisplayTextPatches), nameof(PrefixText));
                if (parameter.Name == "content" && parameter.ParameterType == typeof(GUIContent))
                    return new HarmonyMethod(typeof(DisplayTextPatches), nameof(PrefixContent));
                if (parameter.Name == "texts" && parameter.ParameterType == typeof(string[]))
                    return new HarmonyMethod(typeof(DisplayTextPatches), nameof(PrefixTexts));
            }
            return null;
        }

        private static void PrefixText(ref string text)
        {
            text = DisplayText.Translate(text);
        }

        private static void PrefixContent(ref GUIContent content)
        {
            if (content == null) return;
            string translated = DisplayText.Translate(content.text);
            if (ReferenceEquals(translated, content.text)) return;
            GUIContent copy = new GUIContent(content);
            copy.text = translated;
            content = copy;
        }

        private static void PrefixTexts(ref string[] texts)
        {
            if (texts == null) return;
            string[] copy = null;
            for (int i = 0; i < texts.Length; i++)
            {
                string translated = DisplayText.Translate(texts[i]);
                if (ReferenceEquals(translated, texts[i])) continue;
                if (copy == null) copy = (string[])texts.Clone();
                copy[i] = translated;
            }
            if (copy != null) texts = copy;
        }
    }
}
