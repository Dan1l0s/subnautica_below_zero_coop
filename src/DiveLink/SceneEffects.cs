using HarmonyLib;
using UnityEngine;

namespace BelowZeroDive {
    // A delayed menu coroutine can finish after the scene that owned the disclaimer has unloaded.
    [HarmonyPatch(typeof(StartScreen), "HideDisclaimer")]
    static class UnloadedDisclaimer {
        static bool Prefix(FlashingLightsDisclaimer ___disclaimer) {
            return ___disclaimer;
        }
    }

    [HarmonyPatch(typeof(uGUI_MainMenu), "EnableInput")]
    static class UnloadedMainMenu {
        static bool Prefix(uGUI_GraphicRaycaster ___graphicRaycaster) {
            return ___graphicRaycaster;
        }
    }

    // Brinicle.OnDisable can thaw a creature after Unity releases its ice material.
    [HarmonyPatch(typeof(VFXOverlayMaterial), "ApplyAndForgetOverlay")]
    static class UnloadedOverlayMaterial {
        static bool Prefix(Material __0) {
            return __0;
        }
    }
}
