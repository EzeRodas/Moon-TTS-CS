namespace MoonTTS.Infrastructure.OS.Linux;

/* File Structure:
        - XkbKeysymMapper (Class)
            - ToKeysymName(string mainKey) : string
*/

/* Shared XKB / X11 keysym name mapper used by both Wayland portal and X11 global shortcut hooks */
internal static class XkbKeysymMapper
{
    /* Converts a normalized ShortcutCombo main key into its case-sensitive XKB keysym name */
    public static string ToKeysymName(string mainKey)
    {
        string rawKey = mainKey.Trim();
        return rawKey.ToUpperInvariant() switch
        {
            "ENTER" or "RETURN" => "Return",
            "ESC" or "ESCAPE" => "Escape",
            "SPACE" => "space",
            "TAB" => "Tab",
            "BACKSPACE" => "BackSpace",
            "DELETE" or "DEL" => "Delete",
            "INSERT" or "INS" => "Insert",
            "HOME" => "Home",
            "END" => "End",
            "PAGEUP" or "PAGE_UP" or "PGUP" => "Page_Up",
            "PAGEDOWN" or "PAGE_DOWN" or "PGDN" => "Page_Down",
            "UP" or "ARROWUP" => "Up",
            "DOWN" or "ARROWDOWN" => "Down",
            "LEFT" or "ARROWLEFT" => "Left",
            "RIGHT" or "ARROWRIGHT" => "Right",
            "PLUS" or "ADD" => "plus",
            "MINUS" or "SUBTRACT" => "minus",
            /* Function keys F1-F24 require uppercase 'F' */
            var k when k.Length > 1 && k[0] == 'F' && int.TryParse(k[1..], out _) => k,
            /* Single alphanumeric characters are lowercase in XKB */
            var k when k.Length == 1 => k.ToLowerInvariant(),
            /* Preserve exact casing for other valid XKB keysym names */
            _ => rawKey
        };
    }
}
