using System;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;
using MediaColor = System.Windows.Media.Color;

namespace PdfPrintUtility.Services
{
    public static class AppThemeManager
    {
        private static readonly MediaColor AccentColor = MediaColor.FromRgb(0x25, 0x63, 0xEB);

        public static bool IsDarkActive { get; private set; }

        public static void ApplyTheme(string? mode)
        {
            string normalized = (mode ?? "Light").Trim();
            bool useDark = normalized.Equals("Dark", StringComparison.OrdinalIgnoreCase)
                || (normalized.Equals("System", StringComparison.OrdinalIgnoreCase) && IsWindowsDarkMode());

            IsDarkActive = useDark;
            ApplicationTheme appTheme = useDark ? ApplicationTheme.Dark : ApplicationTheme.Light;

            ApplicationThemeManager.Apply(appTheme, WindowBackdropType.Mica, true);
            ApplicationAccentColorManager.Apply(AccentColor, appTheme, false, true);

            UpdateSemanticResources(useDark);
        }

        public static string ToggleLightDark(string? currentMode)
        {
            bool currentlyDark = (currentMode ?? "Light").Equals("Dark", StringComparison.OrdinalIgnoreCase)
                || ((currentMode ?? "Light").Equals("System", StringComparison.OrdinalIgnoreCase) && IsWindowsDarkMode());

            string next = currentlyDark ? "Light" : "Dark";
            ApplyTheme(next);
            return next;
        }

        private static bool IsWindowsDarkMode()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                object? val = key?.GetValue("AppsUseLightTheme");
                return val is int i && i == 0;
            }
            catch
            {
                return false;
            }
        }

        private static void UpdateSemanticResources(bool dark)
        {
            var res = Application.Current?.Resources;
            if (res == null) return;

            if (dark)
            {
                SetBrush(res, "AppCanvasBrush", MediaColor.FromRgb(0x0F, 0x17, 0x2A));
                SetBrush(res, "SidebarBgBrush", MediaColor.FromRgb(0x11, 0x18, 0x27));
                SetBrush(res, "SurfaceCardBrush", MediaColor.FromRgb(0x1E, 0x29, 0x3B));
                SetBrush(res, "SurfaceElevatedBrush", MediaColor.FromRgb(0x27, 0x34, 0x49));
                SetBrush(res, "SurfaceBorderBrush", MediaColor.FromRgb(0x33, 0x41, 0x55));
                SetBrush(res, "DropzoneBgBrush", MediaColor.FromRgb(0x17, 0x20, 0x33));
                SetBrush(res, "PreviewCanvasBrush", MediaColor.FromRgb(0x0B, 0x11, 0x20));
                SetBrush(res, "FloatingToolbarBrush", MediaColor.FromArgb(0xEC, 0x1E, 0x29, 0x3B));
                SetBrush(res, "NavActiveBgBrush", MediaColor.FromArgb(0x28, 0x3B, 0x82, 0xF6));
                SetBrush(res, "NavHoverBgBrush", MediaColor.FromArgb(0x18, 0x94, 0xA3, 0xB8));
                SetBrush(res, "TextPrimaryBrush", MediaColor.FromRgb(0xF1, 0xF5, 0xF9));
                SetBrush(res, "TextMutedBrush", MediaColor.FromRgb(0x94, 0xA3, 0xB8));
                SetBrush(res, "BadgePdfBgBrush", MediaColor.FromArgb(0x30, 0xEF, 0x44, 0x44));
                SetBrush(res, "BadgePdfFgBrush", MediaColor.FromRgb(0xFC, 0xA5, 0xA5));
                SetBrush(res, "BadgeImgBgBrush", MediaColor.FromArgb(0x30, 0x10, 0xB9, 0x81));
                SetBrush(res, "BadgeImgFgBrush", MediaColor.FromRgb(0x6E, 0xE7, 0xB7));
                SetBrush(res, "BadgeDocBgBrush", MediaColor.FromArgb(0x30, 0x3B, 0x82, 0xF6));
                SetBrush(res, "BadgeDocFgBrush", MediaColor.FromRgb(0x93, 0xC5, 0xFD));
            }
            else
            {
                SetBrush(res, "AppCanvasBrush", MediaColor.FromRgb(0xF1, 0xF5, 0xF9));
                SetBrush(res, "SidebarBgBrush", MediaColor.FromRgb(0xF8, 0xFA, 0xFC));
                SetBrush(res, "SurfaceCardBrush", MediaColor.FromRgb(0xFF, 0xFF, 0xFF));
                SetBrush(res, "SurfaceElevatedBrush", MediaColor.FromRgb(0xF8, 0xFA, 0xFC));
                SetBrush(res, "SurfaceBorderBrush", MediaColor.FromRgb(0xE2, 0xE8, 0xF0));
                SetBrush(res, "DropzoneBgBrush", MediaColor.FromRgb(0xF8, 0xFA, 0xFC));
                SetBrush(res, "PreviewCanvasBrush", MediaColor.FromRgb(0xE2, 0xE8, 0xF0));
                SetBrush(res, "FloatingToolbarBrush", MediaColor.FromArgb(0xF2, 0xFF, 0xFF, 0xFF));
                SetBrush(res, "NavActiveBgBrush", MediaColor.FromArgb(0x18, 0x25, 0x63, 0xEB));
                SetBrush(res, "NavHoverBgBrush", MediaColor.FromArgb(0x0E, 0x0F, 0x17, 0x2A));
                SetBrush(res, "TextPrimaryBrush", MediaColor.FromRgb(0x0F, 0x17, 0x2A));
                SetBrush(res, "TextMutedBrush", MediaColor.FromRgb(0x64, 0x74, 0x8B));
                SetBrush(res, "BadgePdfBgBrush", MediaColor.FromRgb(0xFE, 0xE2, 0xE2));
                SetBrush(res, "BadgePdfFgBrush", MediaColor.FromRgb(0xDC, 0x26, 0x26));
                SetBrush(res, "BadgeImgBgBrush", MediaColor.FromRgb(0xD1, 0xFA, 0xE5));
                SetBrush(res, "BadgeImgFgBrush", MediaColor.FromRgb(0x05, 0x96, 0x69));
                SetBrush(res, "BadgeDocBgBrush", MediaColor.FromRgb(0xDB, 0xEA, 0xFE));
                SetBrush(res, "BadgeDocFgBrush", MediaColor.FromRgb(0x25, 0x63, 0xEB));
            }
        }

        private static void SetBrush(ResourceDictionary res, string key, MediaColor color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            res[key] = brush;
        }
    }
}
