using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PdfPrintUtility.Models
{
    public class PrintSettings
    {
        public string ProfileName { get; set; } = "Default";
        public string DefaultPrinter { get; set; } = string.Empty;
        public short Copies { get; set; } = 1;
        public bool Duplex { get; set; } = false;
        public bool Collate { get; set; } = true;
        public string ColorMode { get; set; } = "Color"; // Color, Grayscale
        public string Orientation { get; set; } = "Auto"; // Auto, Portrait, Landscape
        public string PaperSize { get; set; } = "A4"; // A4, Letter, Legal
        public string WatermarkText { get; set; } = string.Empty;
        public string FitMode { get; set; } = "FitToPage"; // FitToPage, ShrinkToFit, ActualSize
        public string PaperTray { get; set; } = string.Empty; // Empty = Auto (printer default)
    }

    public class SettingsData
    {
        public List<PrintSettings> Profiles { get; set; } = new List<PrintSettings>();
        public string LastUsedProfile { get; set; } = "Default";

        // Window geometry & appearance
        public double WindowWidth { get; set; } = 1180;
        public double WindowHeight { get; set; } = 780;
        public double WindowLeft { get; set; } = double.NaN;
        public double WindowTop { get; set; } = double.NaN;
        public string WindowState { get; set; } = "Normal"; // Normal, Maximized
        public string AppTheme { get; set; } = "Light"; // Light, Dark, System

        // PDF / Image to Word (Gemini OCR) settings
        [JsonIgnore]
        public string GeminiApiKey { get; set; } = string.Empty;
        public string EncryptedGeminiApiKey { get; set; } = string.Empty;
        public string GeminiModel { get; set; } = "auto";
        public bool HasCustomGeminiModel { get; set; } = false;
        public string WordFont { get; set; } = "Nirmala UI";
        public string WordLanguageHint { get; set; } = "Gujarati + English";
        public string WordPageSize { get; set; } = "Auto"; // Auto, Legal, A4, Letter
        public int WordOcrDpi { get; set; } = 250;
        public int WordPageDelayMs { get; set; } = 4500;
        public bool WordPageBreaks { get; set; } = true;
    }

    public static class SettingsManager
    {
        private static readonly string AppDataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PdfPrintUtility");
        private static readonly string SettingsFile = Path.Combine(AppDataFolder, "settings_v2.json");
        private static readonly byte[] DpapiEntropy = Encoding.UTF8.GetBytes("PdfPrintUtility.GeminiKey.v1");
        private static readonly JsonSerializerOptions SettingsJsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
        };

        private static string ProtectApiKey(string plainText)
        {
            if (string.IsNullOrWhiteSpace(plainText)) return string.Empty;
            byte[] bytes = Encoding.UTF8.GetBytes(plainText.Trim());
            byte[] encrypted = ProtectedData.Protect(bytes, DpapiEntropy, DataProtectionScope.CurrentUser);
            return Convert.ToBase64String(encrypted);
        }

        private static string UnprotectApiKey(string cipherBase64)
        {
            if (string.IsNullOrWhiteSpace(cipherBase64)) return string.Empty;
            try
            {
                byte[] encrypted = Convert.FromBase64String(cipherBase64);
                byte[] bytes = ProtectedData.Unprotect(encrypted, DpapiEntropy, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(bytes);
            }
            catch
            {
                return string.Empty;
            }
        }

        public static SettingsData LoadData()
        {
            try
            {
                if (File.Exists(SettingsFile))
                {
                    var json = File.ReadAllText(SettingsFile);
                    var data = JsonSerializer.Deserialize<SettingsData>(json, SettingsJsonOptions);
                    if (data != null && data.Profiles.Count > 0)
                    {
                        data.GeminiApiKey = UnprotectApiKey(data.EncryptedGeminiApiKey);
                        if (!data.HasCustomGeminiModel)
                            data.GeminiModel = "auto";
                        return data;
                    }
                }

                // Fallback to v1 settings
                string v1File = Path.Combine(AppDataFolder, "settings.json");
                if (File.Exists(v1File))
                {
                    var json = File.ReadAllText(v1File);
                    var oldSettings = JsonSerializer.Deserialize<PrintSettings>(json);
                    if (oldSettings != null)
                    {
                        oldSettings.ProfileName = "Default";
                        var data = new SettingsData { LastUsedProfile = "Default" };
                        data.Profiles.Add(oldSettings);
                        return data;
                    }
                }
            }
            catch { }

            var newData = new SettingsData { LastUsedProfile = "Default" };
            newData.Profiles.Add(new PrintSettings { ProfileName = "Default" });
            return newData;
        }

        public static void SaveData(SettingsData data)
        {
            if (!Directory.Exists(AppDataFolder))
            {
                Directory.CreateDirectory(AppDataFolder);
            }

            data.EncryptedGeminiApiKey = ProtectApiKey(data.GeminiApiKey);
            var json = JsonSerializer.Serialize(data, SettingsJsonOptions);
            File.WriteAllText(SettingsFile, json);
        }
    }
}
