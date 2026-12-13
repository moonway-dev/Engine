using Microsoft.Win32;
using System.Globalization;
using System.Security;
using System.Runtime.Versioning;

namespace Engine.Scripting;

public static class Preferences
{
    private static readonly object Sync = new();
    private static readonly Dictionary<string, object> Fallback = new(StringComparer.Ordinal);

    public static bool HasKey(string key)
    {
        ValidateKey(key);
        lock (Sync)
        {
            if (OperatingSystem.IsWindows())
            {
                try
                {
                    using RegistryKey? registry = Open(false);
                    if (registry?.GetValue(key) is not null)
                        return true;
                }
                catch (Exception exception) when (IsRegistryUnavailable(exception))
                {
                }
            }
            return Fallback.ContainsKey(key);
        }
    }

    public static int GetInt(string key, int defaultValue = 0) => Read(key, defaultValue, ParseInt);
    public static float GetFloat(string key, float defaultValue = 0f) => Read(key, defaultValue, ParseFloat);
    public static bool GetBool(string key, bool defaultValue = false) => Read(key, defaultValue, ParseBool);
    public static string GetString(string key, string defaultValue = "") => Read(key, defaultValue, static value => value);
    public static void SetInt(string key, int value) => Write(key, value);
    public static void SetFloat(string key, float value) => Write(key, value.ToString("R", CultureInfo.InvariantCulture));
    public static void SetBool(string key, bool value) => Write(key, value ? 1 : 0);

    public static void SetString(string key, string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        Write(key, value);
    }

    public static void DeleteKey(string key)
    {
        ValidateKey(key);
        lock (Sync)
        {
            Fallback.Remove(key);
            if (!OperatingSystem.IsWindows())
                return;
            try
            {
                using RegistryKey? registry = Open(true);
                registry?.DeleteValue(key, false);
            }
            catch (Exception exception) when (IsRegistryUnavailable(exception))
            {
            }
        }
    }

    public static void DeleteAll()
    {
        lock (Sync)
        {
            Fallback.Clear();
            if (!OperatingSystem.IsWindows())
                return;
            try
            {
                Registry.CurrentUser.DeleteSubKeyTree(RegistryPath, false);
            }
            catch (Exception exception) when (IsRegistryUnavailable(exception))
            {
            }
        }
    }

    private static T Read<T>(string key, T defaultValue, Func<string, T> parse)
    {
        ValidateKey(key);
        lock (Sync)
        {
            if (OperatingSystem.IsWindows())
            {
                try
                {
                    using RegistryKey? registry = Open(false);
                    object? value = registry?.GetValue(key);
                    if (value is not null)
                        return parse(Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty);
                }
                catch (Exception exception) when (IsRegistryUnavailable(exception))
                {
                }
            }
            return Fallback.TryGetValue(key, out object? cached)
                ? cached is T typed ? typed : parse(Convert.ToString(cached, CultureInfo.InvariantCulture) ?? string.Empty)
                : defaultValue;
        }
    }

    private static void Write(string key, object value)
    {
        ValidateKey(key);
        lock (Sync)
        {
            Fallback[key] = value;
            if (!OperatingSystem.IsWindows())
                return;
            try
            {
                using RegistryKey? registry = Open(true);
                registry?.SetValue(key, value, value is int ? RegistryValueKind.DWord : RegistryValueKind.String);
            }
            catch (Exception exception) when (IsRegistryUnavailable(exception))
            {
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private static RegistryKey? Open(bool writable) => writable
        ? Registry.CurrentUser.CreateSubKey(RegistryPath, true)
        : Registry.CurrentUser.OpenSubKey(RegistryPath, false);

    private static string RegistryPath
    {
        get
        {
            string gameName = string.IsNullOrWhiteSpace(Application.GameName) ? "Game" : Application.GameName.Trim();
            foreach (char character in Path.GetInvalidFileNameChars())
                gameName = gameName.Replace(character, '_');
            return $"Software\\{gameName}";
        }
    }

    private static void ValidateKey(string key) => ArgumentException.ThrowIfNullOrWhiteSpace(key);
    private static int ParseInt(string value) => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) ? parsed : 0;
    private static float ParseFloat(string value) => float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed) ? parsed : 0f;
    private static bool ParseBool(string value) => value is "1" || bool.TryParse(value, out bool parsed) && parsed;
    private static bool IsRegistryUnavailable(Exception exception) => exception is PlatformNotSupportedException or UnauthorizedAccessException or IOException or SecurityException;
}
