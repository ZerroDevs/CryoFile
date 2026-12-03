using System.Management;
using CryoFile.Models;
using Microsoft.Win32;

namespace CryoFile.Services;

/// <summary>
/// Reads and updates Windows virtual memory and SSD-wear management flags.
/// </summary>
public sealed class MemoryTweaksService
{
    private const string MemoryManagementKeyPath =
        @"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management";

    private const string ClearPageFileAtShutdownValue = "ClearPageFileAtShutdown";
    private const string DisablePagingExecutiveValue = "DisablePagingExecutive";
    private const string MmAgentNamespace = @"\\.\Root\Microsoft\Windows\PS_MMAgent";
    private const string MmAgentClass = "PS_MMAgent";

    public MemoryTweaksState GetState()
    {
        using RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using RegistryKey? key = baseKey.OpenSubKey(MemoryManagementKeyPath, writable: false);

        bool clearAtShutdown = ReadDwordBool(key, ClearPageFileAtShutdownValue);
        bool disablePagingExec = ReadDwordBool(key, DisablePagingExecutiveValue);
        bool? memoryCompression = GetMemoryCompressionState();

        return new MemoryTweaksState(
            clearAtShutdown,
            disablePagingExec,
            memoryCompression);
    }

    public void SetClearPageFileAtShutdown(bool enabled)
    {
        WriteDwordBool(ClearPageFileAtShutdownValue, enabled);
    }

    public void SetDisablePagingExecutive(bool enabled)
    {
        WriteDwordBool(DisablePagingExecutiveValue, enabled);
    }

    public void SetMemoryCompression(bool enabled)
    {
        using var mmClass = new ManagementClass(MmAgentNamespace, MmAgentClass, null);
        using ManagementBaseObject inParams = mmClass.GetMethodParameters(enabled ? "Enable" : "Disable");
        inParams["MemoryCompression"] = true;

        using ManagementBaseObject outParams = mmClass.InvokeMethod(enabled ? "Enable" : "Disable", inParams, null);
        uint returnCode = Convert.ToUInt32(outParams["ReturnValue"] ?? 0);
        if (returnCode != 0)
        {
            throw new InvalidOperationException($"PS_MMAgent returned error code {returnCode}.");
        }
    }

    private static bool? GetMemoryCompressionState()
    {
        try
        {
            using var mmClass = new ManagementClass(MmAgentNamespace, MmAgentClass, null);
            using ManagementBaseObject outParams = mmClass.InvokeMethod("Get", null, null);
            if (outParams["CmdletOutput"] is ManagementBaseObject output &&
                output["MemoryCompression"] is bool compressionEnabled)
            {
                return compressionEnabled;
            }
        }
        catch
        {
            // Ignore on older/unsupported Windows SKUs.
        }

        return null;
    }

    private static bool ReadDwordBool(RegistryKey? key, string valueName)
    {
        if (key?.GetValue(valueName) is int dword)
        {
            return dword != 0;
        }

        return false;
    }

    private static void WriteDwordBool(string valueName, bool enabled)
    {
        using RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using RegistryKey? key = baseKey.OpenSubKey(MemoryManagementKeyPath, writable: true)
            ?? throw new InvalidOperationException(
                $@"Unable to open HKLM\{MemoryManagementKeyPath} for writing.");

        key.SetValue(valueName, enabled ? 1 : 0, RegistryValueKind.DWord);
    }
}
