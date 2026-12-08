namespace LinkShelf;

/// <summary>Puts text on the Windows clipboard.</summary>
internal static class __HELPER__
{
    public static void CopyText(string text) => System.Windows.Clipboard.SetText(text);
}
