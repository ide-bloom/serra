using System.Globalization;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Serra.Policy;

/// <summary>
/// Captures and restores an image's whole key under
/// <c>HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options</c>, which is where
/// <c>Set-ProcessMitigation</c> stores per-image mitigation settings (<c>MitigationOptions</c>,
/// <c>MitigationAuditOptions</c> and related values). Restoring the whole key, rather than the values
/// Serra believes it touched, is what makes rollback exact.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class RegistryImageSettingsStore : IImageSettingsStore
{
    public const string IfeoPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options";

    public ImageSettingsSnapshot Capture(string image)
    {
        ExploitProtectionXml.ValidateExecutable(image);
        using var key = Registry.LocalMachine.OpenSubKey($@"{IfeoPath}\{image}", writable: false);
        return key is null ? new ImageSettingsSnapshot(image, false, null) : new ImageSettingsSnapshot(image, true, CaptureKey(key));
    }

    public void Restore(ImageSettingsSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        // Validation guards against ever deleting the Image File Execution Options root itself.
        ExploitProtectionXml.ValidateExecutable(snapshot.Image);
        using var ifeo = Registry.LocalMachine.OpenSubKey(IfeoPath, writable: true)
            ?? throw new InvalidOperationException("Image File Execution Options key is missing.");
        if (ifeo.OpenSubKey(snapshot.Image) is { } existing)
        {
            existing.Dispose();
            ifeo.DeleteSubKeyTree(snapshot.Image, throwOnMissingSubKey: false);
        }

        if (snapshot.Existed && snapshot.Key is not null)
        {
            using var created = ifeo.CreateSubKey(snapshot.Image, writable: true);
            WriteKey(created, snapshot.Key);
        }
    }

    private static RegistryKeySnapshot CaptureKey(RegistryKey key)
    {
        var values = new List<RegistryValueSnapshot>();
        foreach (var name in key.GetValueNames().Order(StringComparer.OrdinalIgnoreCase))
        {
            var kind = key.GetValueKind(name);
            var raw = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            values.Add(new RegistryValueSnapshot(name, kind.ToString(), Encode(kind, raw)));
        }

        var subKeys = new SortedDictionary<string, RegistryKeySnapshot>(StringComparer.OrdinalIgnoreCase);
        foreach (var sub in key.GetSubKeyNames())
        {
            using var child = key.OpenSubKey(sub, writable: false);
            if (child is not null)
            {
                subKeys[sub] = CaptureKey(child);
            }
        }

        return new RegistryKeySnapshot(values, subKeys);
    }

    private static void WriteKey(RegistryKey key, RegistryKeySnapshot snapshot)
    {
        foreach (var value in snapshot.Values)
        {
            var kind = Enum.Parse<RegistryValueKind>(value.Kind);
            key.SetValue(value.Name, Decode(kind, value.Data), kind);
        }

        foreach (var (name, sub) in snapshot.SubKeys)
        {
            using var child = key.CreateSubKey(name, writable: true);
            WriteKey(child, sub);
        }
    }

    internal static string Encode(RegistryValueKind kind, object? raw) => kind switch
    {
        RegistryValueKind.String or RegistryValueKind.ExpandString => (string?)raw ?? string.Empty,
        RegistryValueKind.MultiString => string.Join('\0', (string[]?)raw ?? []),
        RegistryValueKind.DWord => ((int)(raw ?? 0)).ToString(CultureInfo.InvariantCulture),
        RegistryValueKind.QWord => ((long)(raw ?? 0L)).ToString(CultureInfo.InvariantCulture),
        _ => Convert.ToBase64String(raw as byte[] ?? []),
    };

    internal static object Decode(RegistryValueKind kind, string data) => kind switch
    {
        RegistryValueKind.String or RegistryValueKind.ExpandString => data,
        RegistryValueKind.MultiString => data.Length == 0 ? Array.Empty<string>() : data.Split('\0'),
        RegistryValueKind.DWord => int.Parse(data, CultureInfo.InvariantCulture),
        RegistryValueKind.QWord => long.Parse(data, CultureInfo.InvariantCulture),
        _ => Convert.FromBase64String(data),
    };
}
