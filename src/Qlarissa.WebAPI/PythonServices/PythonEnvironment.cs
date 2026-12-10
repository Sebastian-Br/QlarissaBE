namespace Qlarissa.WebAPI.PythonServices;

/// <summary>
/// A conda/miniforge interpreter started without "conda activate" cannot find the DLLs of its native packages
/// (numpy, pandas, ssl, ...) and dies at import with 0xC06D007F (exit code -1066598273). Activation only prepends
/// these directories to PATH, so the supervisor does the same for the child.
/// </summary>
internal static class PythonEnvironment
{
    public static IReadOnlyList<string> DllDirectories(string pythonExecutable)
    {
        var root = Path.GetDirectoryName(pythonExecutable);
        if (string.IsNullOrEmpty(root)) return [];
        // Plain (non-conda) installs and venvs have no Library directory and need nothing.
        if (!Directory.Exists(Path.Combine(root, "Library", "bin"))) return [];
        return new[]
            {
                root,
                Path.Combine(root, "Library", "mingw-w64", "bin"),
                Path.Combine(root, "Library", "usr", "bin"),
                Path.Combine(root, "Library", "bin"),
                Path.Combine(root, "Scripts")
            }
            .Where(Directory.Exists).ToList();
    }

    public static string PrependToPath(IEnumerable<string> directories, string? currentPath)
    {
        var existing = (currentPath ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        return string.Join(Path.PathSeparator, directories.Concat(existing));
    }
}
