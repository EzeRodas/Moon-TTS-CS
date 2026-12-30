namespace MoonTTS.CLI.Utilities;

/* File Structure:
        - Terminal (Class)
            - Info(string message) : void
            - Success(string message) : void
            - Warning(string message) : void
            - Error(string message) : void
            - Muted(string message) : void
            - Table(string title, string[] headers, IEnumerable<string[]> rows) : void
            - RenderProgressBar(string prefix, int percentage, int barWidth) : void
            - Confirm(string prompt, bool defaultYes) : bool
            - UseColors(bool isError) : bool
            - WriteColored(TextWriter writer, ConsoleColor? color, string message, bool isError) : void
            - RenderCardView(string title, string[] headers, List<string[]> rows, bool useColors) : void
            - Truncate(string text, int max) : string
*/

/* Accessible terminal output helper respecting NO_COLOR, stdout/stderr separation, light themes, and redirection */
public class Terminal
{
    /* Writes an informational line to stdout */
    public static void Info(string message) =>
        WriteColored(Console.Out, ConsoleColor.Cyan, message, isError: false);

    /* Writes a success line to stdout */
    public static void Success(string message) =>
        WriteColored(Console.Out, ConsoleColor.Green, message, isError: false);

    /* Writes a warning line to stdout */
    public static void Warning(string message) =>
        WriteColored(Console.Out, ConsoleColor.Yellow, message, isError: false);

    /* Writes an error line to stderr */
    public static void Error(string message) =>
        WriteColored(Console.Error, ConsoleColor.Red, message, isError: true);

    /* Writes secondary hint text to stdout using default foreground when colors are disabled */
    public static void Muted(string message) =>
        WriteColored(Console.Out, ConsoleColor.DarkGray, message, isError: false);

    /* Returns true only when NO_COLOR is unset and the target stream is not redirected */
    private static bool UseColors(bool isError)
    {
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NO_COLOR")))
            return false;

        return isError ? !Console.IsErrorRedirected : !Console.IsOutputRedirected;
    }

    /* Writes a line with optional ANSI color while preserving the terminal's default foreground for readability */
    private static void WriteColored(TextWriter writer, ConsoleColor? color, string message, bool isError)
    {
        bool useColors = UseColors(isError) && color.HasValue;
        if (useColors)
            Console.ForegroundColor = color!.Value;

        writer.WriteLine(message);

        if (useColors)
            Console.ResetColor();
    }

    /* Renders a formatted table; leaves all column values untruncated when stdout is redirected for piping */
    public static void Table(string title, string[] headers, IEnumerable<string[]> rows)
    {
        var rowList = rows.Select(r => r ?? Array.Empty<string>()).ToList();
        int colCount = headers.Length;
        if (colCount == 0) return;

        bool redirected = Console.IsOutputRedirected;
        bool useColors = UseColors(isError: false);

        /* Safely query terminal width; fallback to 120 if redirected or headless */
        int termWidth = 120;
        if (!redirected)
        {
            try
            {
                if (Console.WindowWidth > 20)
                    termWidth = Console.WindowWidth;
            }
            catch
            {
                termWidth = 120;
            }
        }

        /* Calculate natural max width per column */
        int[] widths = new int[colCount];
        for (int i = 0; i < colCount; i++)
        {
            int max = headers[i].Length;
            foreach (var row in rowList)
            {
                if (i < row.Length && row[i] != null)
                    max = Math.Max(max, row[i].Length);
            }
            widths[i] = max;
        }

        const int colGap = 2;
        int totalGap = (colCount - 1) * colGap;
        int totalNeeded = widths.Sum() + totalGap;

        /* Only shrink columns or switch to card view on interactive terminals so piped IDs are never truncated */
        if (!redirected)
        {
            while (totalNeeded > termWidth)
            {
                int widestCol = -1;
                int maxW = 0;
                for (int i = 0; i < colCount; i++)
                {
                    int minW = Math.Max(headers[i].Length, 6);
                    if (widths[i] > minW && widths[i] > maxW)
                    {
                        maxW = widths[i];
                        widestCol = i;
                    }
                }

                if (widestCol == -1)
                    break;

                widths[widestCol]--;
                totalNeeded--;
            }

            if (termWidth < 50 || totalNeeded > termWidth)
            {
                RenderCardView(title, headers, rowList, useColors);
                return;
            }
        }

        if (!string.IsNullOrWhiteSpace(title))
        {
            if (useColors) Console.ForegroundColor = ConsoleColor.Cyan;
            Console.WriteLine($"\n=== {title} ===");
            if (useColors) Console.ResetColor();
        }

        /* Header uses default terminal foreground so both dark and light themes stay legible */
        for (int i = 0; i < colCount; i++)
        {
            string h = redirected ? headers[i] : Truncate(headers[i], widths[i]);
            Console.Write(h.PadRight(widths[i]));
            if (i < colCount - 1) Console.Write(new string(' ', colGap));
        }
        Console.WriteLine();

        /* Divider */
        if (useColors) Console.ForegroundColor = ConsoleColor.DarkGray;
        for (int i = 0; i < colCount; i++)
        {
            Console.Write(new string('-', widths[i]));
            if (i < colCount - 1) Console.Write(new string(' ', colGap));
        }
        Console.WriteLine();
        if (useColors) Console.ResetColor();

        /* Rows */
        foreach (var row in rowList)
        {
            for (int i = 0; i < colCount; i++)
            {
                string raw = (i < row.Length && row[i] != null) ? row[i] : "";
                string cell = redirected ? raw : Truncate(raw, widths[i]);

                bool coloredCell = false;
                if (useColors)
                {
                    if (cell == "ACTIVE" || cell == "Yes" || cell.Contains("Enabled"))
                    {
                        Console.ForegroundColor = ConsoleColor.Green;
                        coloredCell = true;
                    }
                    else if (cell == "No" || cell.Contains("Disabled"))
                    {
                        Console.ForegroundColor = ConsoleColor.Red;
                        coloredCell = true;
                    }
                }

                Console.Write(cell.PadRight(widths[i]));
                if (coloredCell) Console.ResetColor();

                if (i < colCount - 1) Console.Write(new string(' ', colGap));
            }
            Console.WriteLine();
        }
        Console.WriteLine();
    }

    /* Renders a vertical key-value list for narrow interactive displays */
    private static void RenderCardView(string title, string[] headers, List<string[]> rows, bool useColors)
    {
        if (!string.IsNullOrWhiteSpace(title))
        {
            if (useColors) Console.ForegroundColor = ConsoleColor.Cyan;
            Console.WriteLine($"\n=== {title} ===");
            if (useColors) Console.ResetColor();
        }

        foreach (var row in rows)
        {
            string primary = row.Length > 0 ? row[0] : "";
            Console.WriteLine($"• {primary}");

            for (int i = 1; i < headers.Length && i < row.Length; i++)
            {
                if (useColors) Console.ForegroundColor = ConsoleColor.DarkGray;
                Console.Write($"  {headers[i]}: ");
                if (useColors) Console.ResetColor();

                string val = row[i];
                bool coloredVal = false;
                if (useColors)
                {
                    if (val == "ACTIVE" || val == "Yes")
                    {
                        Console.ForegroundColor = ConsoleColor.Green;
                        coloredVal = true;
                    }
                    else if (val == "No")
                    {
                        Console.ForegroundColor = ConsoleColor.Red;
                        coloredVal = true;
                    }
                }

                Console.WriteLine(val);
                if (coloredVal) Console.ResetColor();
            }
            Console.WriteLine();
        }
    }

    /* Truncates text exceeding maximum column width with an ellipsis */
    private static string Truncate(string text, int max)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= max) return text;
        if (max <= 3) return text[..max];
        return text[..(max - 3)] + "...";
    }

    /* Renders progress inline on interactive terminals or as clean newline percentages when redirected */
    public static void RenderProgressBar(string prefix, int percentage, int barWidth = 30)
    {
        int clamped = Math.Clamp(percentage, 0, 100);
        if (Console.IsOutputRedirected)
        {
            Console.WriteLine($"{prefix} {clamped}%");
            return;
        }

        int filled = (int)Math.Round((double)clamped / 100 * barWidth);
        string bar = new string('#', filled) + new string('-', barWidth - filled);
        Console.Write($"\r{prefix} [{bar}] {clamped,3}%");
        if (clamped >= 100) Console.WriteLine();
    }

    /* Prompts the user for a yes/no confirmation on stdin */
    public static bool Confirm(string prompt, bool defaultYes = false)
    {
        string hint = defaultYes ? "Y/n" : "y/N";
        Console.Write($"{prompt} [{hint}]: ");
        string? input = Console.ReadLine()?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(input)) return defaultYes;
        return input == "y" || input == "yes";
    }
}