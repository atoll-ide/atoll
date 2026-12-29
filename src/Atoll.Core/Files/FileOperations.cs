using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace Atoll.Core.Files;

/// <summary>Why a file or a folder cannot have a name.</summary>
public enum NameProblem
{
    Empty,

    /// <summary>A character Windows does not allow, or a separator where only a name is asked for.</summary>
    InvalidCharacter,

    /// <summary>CON, NUL, COM1…: names of devices.</summary>
    Reserved,

    /// <summary>Windows drops a dot or a space at the end, so the file would get another name.</summary>
    EndsWithDotOrSpace,

    Exists,
}

/// <summary>Creating, renaming and deleting files and folders for the file tree. Nothing here overwrites a file.</summary>
public static class FileOperations
{
    private static readonly HashSet<string> Reserved = new(
        new[] { "CON", "PRN", "AUX", "NUL" }.Concat(Enumerable.Range(1, 9).SelectMany(i => new[] { $"COM{i}", $"LPT{i}" })),
        StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Checks a new file or folder in <paramref name="folder"/>. The name may have folders in it
    /// ("components/Button.tsx"): they are made too. It never leads out of the folder.
    /// </summary>
    public static NameProblem? CheckNew(string folder, string name)
    {
        var parts = Parts(name);
        for (var i = 0; i < parts.Length; i++)
        {
            if (CheckPart(parts[i]) is { } problem)
            {
                return problem;
            }

            folder = Path.Combine(folder, parts[i]);
            if (File.Exists(folder) || (i == parts.Length - 1 && Directory.Exists(folder)))
            {
                return NameProblem.Exists;
            }
        }

        return null;
    }

    /// <summary>Checks another name for a file or a folder; changing only the case of letters is fine.</summary>
    public static NameProblem? CheckRename(string path, string name)
    {
        if (CheckPart(name) is { } problem)
        {
            return problem;
        }

        var target = Renamed(path, name);
        return !string.Equals(target, path, StringComparison.OrdinalIgnoreCase) && (File.Exists(target) || Directory.Exists(target))
            ? NameProblem.Exists
            : null;
    }

    /// <summary>The path a new file or folder gets, with the system's separators.</summary>
    public static string PathOf(string folder, string name) => Path.Combine([folder, .. Parts(name)]);

    public static string Renamed(string path, string name) => Path.Combine(Path.GetDirectoryName(path)!, name);

    /// <summary>Creates an empty file and the folders on the way to it; fails if there is one.</summary>
    public static void CreateFile(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var _ = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
    }

    /// <summary>Renames or moves a file or a folder; fails if the new path is taken.</summary>
    public static void Move(string from, string to)
    {
        if (Directory.Exists(from))
        {
            Directory.Move(from, to);
        }
        else
        {
            File.Move(from, to, overwrite: false);
        }
    }

    /// <summary>Whether something may go into a folder: not a folder into itself or into one inside it.</summary>
    public static bool FitsInto(string path, string folder) => Follow(folder, path, path) is null;

    /// <summary>The path of a copy in a folder: the same name, else "name copy.ext", "name copy 2.ext"…</summary>
    public static string FreePath(string folder, string name)
    {
        var path = Path.Combine(folder, name);
        // ".gitignore" is all name, no extension
        var extension = Path.GetFileNameWithoutExtension(name).Length > 0 ? Path.GetExtension(name) : "";
        var stem = name[..^extension.Length];
        for (var i = 1; File.Exists(path) || Directory.Exists(path); i++)
        {
            path = Path.Combine(folder, $"{stem} copy{(i == 1 ? "" : " " + i)}{extension}");
        }

        return path;
    }

    /// <summary>
    /// Copies a file or a folder; fails if the new path is taken. Links inside a folder are left out: what they
    /// point to may be large, elsewhere, or the folder itself.
    /// </summary>
    /// <returns>The links left out.</returns>
    public static IReadOnlyList<string> Copy(string from, string to)
    {
        var skipped = new List<string>();
        if (!Directory.Exists(from))
        {
            File.Copy(from, to, overwrite: false);
            return skipped;
        }

        if (!FitsInto(from, to) || File.Exists(to) || Directory.Exists(to))
        {
            throw new IOException(to);
        }

        CopyFolder(new DirectoryInfo(from), to);
        return skipped;

        void CopyFolder(DirectoryInfo source, string target)
        {
            Directory.CreateDirectory(target);
            foreach (var entry in source.EnumerateFileSystemInfos().ToList())
            {
                if (entry.LinkTarget is not null)
                {
                    skipped.Add(entry.FullName);
                }
                else if (entry is DirectoryInfo folder)
                {
                    CopyFolder(folder, Path.Combine(target, folder.Name));
                }
                else
                {
                    ((FileInfo)entry).CopyTo(Path.Combine(target, entry.Name), overwrite: false);
                }
            }
        }
    }

    /// <summary>The window of Windows where the user picks a program for the file; the choice is for this time only.</summary>
    public static void OpenWith(string path, IntPtr owner)
    {
        var info = new OpenAsInfo { File = Path.GetFullPath(path), Flags = 0x04 | 0x20 }; // EXEC, HIDE_REGISTRATION
        var result = SHOpenWithDialog(owner, ref info);
        if (result < 0 && result != unchecked((int)0x800704C7)) // closed without a choice
        {
            throw new IOException(Marshal.GetExceptionForHR(result)?.Message ?? $"0x{result:X}");
        }
    }

    /// <summary>Where a path is after <paramref name="from"/> (it or a folder above it) became <paramref name="to"/>; null when it is elsewhere.</summary>
    public static string? Follow(string path, string from, string to)
    {
        if (string.Equals(path, from, StringComparison.OrdinalIgnoreCase))
        {
            return to;
        }

        return path.StartsWith(from + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? to + path[from.Length..] : null;
    }

    /// <summary>
    /// Moves a file or a folder to the Recycle Bin. Where there is none (a network drive) Windows itself asks
    /// before it deletes for good.
    /// </summary>
    /// <param name="owner">The window for that question.</param>
    /// <returns>false: the user said no to it.</returns>
    public static bool MoveToRecycleBin(string path, IntPtr owner)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException();
        }

        var operation = new ShellOperation
        {
            Owner = owner,
            Function = 3, // FO_DELETE
            From = Path.GetFullPath(path) + "\0", // a list of paths: it ends with an empty one
            Flags = 0x0040 | 0x0010 | 0x0004 | 0x0400 | 0x4000, // ALLOWUNDO, NOCONFIRMATION, SILENT, NOERRORUI, WANTNUKEWARNING
        };
        var result = SHFileOperation(ref operation);
        if (operation.Aborted || result is 1223 or 0x75) // ERROR_CANCELLED, DE_OPCANCELLED
        {
            return false;
        }

        if (result != 0 || File.Exists(path) || Directory.Exists(path))
        {
            throw new IOException(result is 32 or 5 or 0 or 0x78 ? InUse(result) : $"Windows: 0x{result:X}");
        }

        return true;
    }

    private static string InUse(int result) => new System.ComponentModel.Win32Exception(result is 5 or 0x78 ? 5 : 32).Message;

    private static string[] Parts(string name) => name.Split('/', '\\');

    private static NameProblem? CheckPart(string name)
    {
        if (name.Length == 0)
        {
            return NameProblem.Empty;
        }

        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return NameProblem.InvalidCharacter;
        }

        if (name[^1] is '.' or ' ')
        {
            return NameProblem.EndsWithDotOrSpace;
        }

        return Reserved.Contains(name.Split('.')[0].TrimEnd()) ? NameProblem.Reserved : null;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellOperation
    {
        public IntPtr Owner;
        public uint Function;
        [MarshalAs(UnmanagedType.LPWStr)] public string From;
        [MarshalAs(UnmanagedType.LPWStr)] public string? To;
        public ushort Flags;
        [MarshalAs(UnmanagedType.Bool)] public bool Aborted;
        public IntPtr NameMappings;
        [MarshalAs(UnmanagedType.LPWStr)] public string? ProgressTitle;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OpenAsInfo
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string File;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Class;
        public uint Flags;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHOpenWithDialog(IntPtr owner, ref OpenAsInfo info);

    [DllImport("shell32.dll", EntryPoint = "SHFileOperationW", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref ShellOperation operation);
}
