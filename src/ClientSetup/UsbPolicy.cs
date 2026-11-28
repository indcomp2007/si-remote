using Microsoft.Win32;

namespace SIRemote;

/// <summary>
/// USB drives on this PC: "allow", "ro" (read only) or "block". The connector service (SYSTEM) applies the mode the SI Remote
/// service asks for and keeps it in HKLM\SOFTWARE\SIRemote\Usb. Only the registry values named here are ever written or deleted.
/// </summary>
internal static class UsbPolicy
{
    public const string Allow = "allow";
    public const string ReadOnly = "ro";
    public const string Block = "block";

    const string StoreKey = @"SOFTWARE\SIRemote";
    const string StoreValue = "Usb";
    const string PolicyRoot = @"SOFTWARE\Policies\Microsoft\Windows\RemovableStorageDevices";
    const string RemovableDisks = "{53f5630d-b6bf-11d0-94f2-00a0c91efb8b}";
    static readonly string[] PortableDevices = { "{6AC27878-A6FA-4155-BA85-F98F491D4F33}", "{F33FDC04-D1AC-4E8E-9A30-19BBD4B108AE}" };
    const string StorageKey = @"SYSTEM\CurrentControlSet\Control\StorageDevicePolicies";
    const string UsbStorKey = @"SYSTEM\CurrentControlSet\Services\USBSTOR";

    public static bool IsMode(string? mode) => mode is Allow or ReadOnly or Block;

    /// <summary>
    /// The mode SI Remote applied on this PC. "allow" when it never limited USB drives here: SI Remote then has changed nothing,
    /// so limits that someone else set on this PC stay untouched until an administrator picks Read only or Block.
    /// </summary>
    public static string Current()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(StoreKey);
            return k?.GetValue(StoreValue) is string s && IsMode(s) ? s : Allow;
        }
        catch
        {
            return Allow;
        }
    }

    /// <summary>
    /// Writes the registry values for <paramref name="mode"/> and remembers the mode. Every step is tried; false when one failed
    /// (the mode is then not remembered, so the next check-in tries again). Needs SYSTEM or administrator rights.
    /// </summary>
    public static bool Apply(string mode)
    {
        if (!IsMode(mode)) return false;
        var ok = true;
        switch (mode)
        {
            case Block:
                // Nothing on a USB drive can be read, written or run; the USB storage driver does not start for new drives.
                ok &= SetDeny(RemovableDisks, true, true, true);
                foreach (var cls in PortableDevices) ok &= SetDeny(cls, true, true, true);
                ok &= SetUsbStorStart(4);
                break;
            case ReadOnly:
                // As "allow", except that nothing can be written to a USB drive.
                ok &= SetDeny(RemovableDisks, false, true, false);
                foreach (var cls in PortableDevices) ok &= SetDeny(cls, false, false, false);
                ok &= SetWriteProtect(true);
                ok &= SetUsbStorStart(3);
                break;
            default:
                ok &= SetDeny(RemovableDisks, false, false, false);
                foreach (var cls in PortableDevices) ok &= SetDeny(cls, false, false, false);
                ok &= SetWriteProtect(false);
                ok &= SetUsbStorStart(3);
                break;
        }
        if (!ok) return false;
        try
        {
            using var k = Registry.LocalMachine.CreateSubKey(StoreKey);
            k.SetValue(StoreValue, mode);
            return true;
        }
        catch (Exception e)
        {
            Log.Write($"USB drives: the setting could not be saved: {e.Message}");
            return false;
        }
    }

    /// <summary>
    /// Removes the limits SI Remote put on USB drives and forgets the mode (used when SI Remote is removed from this PC).
    /// Does nothing to the registry when SI Remote never limited USB drives here. Never throws.
    /// </summary>
    public static void Reset()
    {
        try
        {
            var mode = Current();
            if (mode != Allow)
            {
                if (Apply(Allow)) Log.Write($"USB drives work as normal again (they were set to {mode})");
                else Log.Write("USB drives: not every limit could be removed");
            }
            using var k = Registry.LocalMachine.OpenSubKey(StoreKey, true);
            k?.DeleteValue(StoreValue, false);
        }
        catch (Exception e)
        {
            Log.Write($"USB drives: reset failed: {e.Message}");
        }
    }

    /// <summary>Deny_Read / Deny_Write / Deny_Execute = 1 for each true flag; the value is deleted for each false flag.</summary>
    static bool SetDeny(string cls, bool read, bool write, bool execute)
    {
        var path = PolicyRoot + "\\" + cls;
        try
        {
            if (!read && !write && !execute)
            {
                using var existing = Registry.LocalMachine.OpenSubKey(path, true);
                if (existing is null) return true; // nothing to delete
                existing.DeleteValue("Deny_Read", false);
                existing.DeleteValue("Deny_Write", false);
                existing.DeleteValue("Deny_Execute", false);
                return true;
            }
            using var k = Registry.LocalMachine.CreateSubKey(path);
            SetOrDelete(k, "Deny_Read", read);
            SetOrDelete(k, "Deny_Write", write);
            SetOrDelete(k, "Deny_Execute", execute);
            return true;
        }
        catch (Exception e)
        {
            Log.Write($"USB drives: {cls} could not be changed: {e.Message}");
            return false;
        }
    }

    static void SetOrDelete(RegistryKey k, string name, bool on)
    {
        if (on) k.SetValue(name, 1, RegistryValueKind.DWord);
        else k.DeleteValue(name, false);
    }

    /// <summary>StorageDevicePolicies\WriteProtect = 1, or deleted.</summary>
    static bool SetWriteProtect(bool on)
    {
        try
        {
            if (on)
            {
                using var k = Registry.LocalMachine.CreateSubKey(StorageKey);
                k.SetValue("WriteProtect", 1, RegistryValueKind.DWord);
            }
            else
            {
                using var k = Registry.LocalMachine.OpenSubKey(StorageKey, true);
                k?.DeleteValue("WriteProtect", false);
            }
            return true;
        }
        catch (Exception e)
        {
            Log.Write($"USB drives: write protection could not be changed: {e.Message}");
            return false;
        }
    }

    /// <summary>USBSTOR\Start: 3 = the USB storage driver starts when a drive is plugged in, 4 = it never starts.</summary>
    static bool SetUsbStorStart(int start)
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(UsbStorKey, true);
            if (k is null)
            {
                // The driver is not on this PC at all; there is nothing to switch.
                Log.Write("USB drives: the USB storage driver is not installed on this PC");
                return true;
            }
            k.SetValue("Start", start, RegistryValueKind.DWord);
            return true;
        }
        catch (Exception e)
        {
            Log.Write($"USB drives: the USB storage driver setting could not be changed: {e.Message}");
            return false;
        }
    }
}
