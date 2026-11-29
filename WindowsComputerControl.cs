using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;

namespace Ela.Desktop;

internal sealed record DesktopWindow(int WindowId, string Title, string Application, int Left, int Top, int Width, int Height);
internal sealed record DesktopObservation(string Details, byte[] Png);

/// <summary>Small, local-only Windows UI control surface for user-requested tasks.</summary>
internal static class WindowsComputerControl
{
    private const int MaxTextLength = 1200;
    private const int MaxObservedElements = 110;
    private static readonly HashSet<string> DeniedProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "ELA", "LockApp", "LogonUI", "CredentialUIBroker", "SecHealthUI", "SecurityHealthSystray"
    };

    private static readonly Dictionary<string, ushort> VirtualKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ENTER"] = 0x0D, ["ESC"] = 0x1B, ["TAB"] = 0x09, ["SPACE"] = 0x20,
        ["BACKSPACE"] = 0x08, ["DELETE"] = 0x2E, ["ARROWUP"] = 0x26, ["ARROWDOWN"] = 0x28,
        ["ARROWLEFT"] = 0x25, ["ARROWRIGHT"] = 0x27, ["HOME"] = 0x24, ["END"] = 0x23,
        ["PAGEUP"] = 0x21, ["PAGEDOWN"] = 0x22,
        ["A"] = 0x41, ["C"] = 0x43, ["N"] = 0x4E, ["O"] = 0x4F, ["P"] = 0x50,
        ["S"] = 0x53, ["V"] = 0x56, ["X"] = 0x58, ["Y"] = 0x59, ["Z"] = 0x5A,
        ["F4"] = 0x73
    };

    public static IReadOnlyList<DesktopWindow> ListWindows()
    {
        var results = new List<DesktopWindow>();
        var ownProcessId = Environment.ProcessId;
        EnumWindows((handle, _) =>
        {
            if (!IsWindowVisible(handle) || GetWindow(handle, 4 /* GW_OWNER */) != IntPtr.Zero) return true;
            var title = ReadWindowTitle(handle);
            if (string.IsNullOrWhiteSpace(title)) return true;
            GetWindowThreadProcessId(handle, out var processId);
            if (processId == ownProcessId || processId == 0) return true;
            string processName;
            try { processName = Process.GetProcessById((int)processId).ProcessName; }
            catch { return true; }
            if (DeniedProcesses.Contains(processName) || !TryGetBounds(handle, out var bounds)) return true;
            results.Add(new DesktopWindow(handle.ToInt32(), title, processName,
                bounds.Left, bounds.Top, bounds.Width, bounds.Height));
            return true;
        }, IntPtr.Zero);

        // Explorer's desktop may be hidden or owned while another window is in front.
        // Add the shell desktop explicitly so the model gets a stable target handle.
        var desktop = FindWindow("Progman", "Program Manager");
        if (desktop != IntPtr.Zero && IsWindow(desktop) && TryGetBounds(desktop, out var desktopBounds))
            results.RemoveAll(window => window.WindowId == desktop.ToInt32());
        if (desktop != IntPtr.Zero && IsWindow(desktop) && TryGetBounds(desktop, out desktopBounds))
            results.Add(new DesktopWindow(desktop.ToInt32(), "Windows-Desktop (Program Manager)", "explorer",
                desktopBounds.Left, desktopBounds.Top, desktopBounds.Width, desktopBounds.Height));

        return results.OrderByDescending(window => window.WindowId == GetForegroundWindow().ToInt32())
            .Take(40).ToArray();
    }

    public static DesktopObservation Observe(int windowId)
    {
        var handle = GetAllowedWindow(windowId, allowDesktopPointerTarget: true);
        Activate(windowId);
        var details = DescribeWindow(handle);
        if (!TryGetBounds(handle, out var rect)) throw new InvalidOperationException("Das Fenster hat keine sichtbare Größe.");
        using var original = new Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(original))
        {
            graphics.CopyFromScreen(rect.Left, rect.Top, 0, 0, original.Size, CopyPixelOperation.SourceCopy);
        }

        using var scaled = ScaleForVision(original, 1280);
        using var output = new MemoryStream();
        scaled.Save(output, ImageFormat.Png);
        return new DesktopObservation(details, output.ToArray());
    }

    public static string Activate(int windowId)
    {
        var handle = GetAllowedWindow(windowId, allowDesktopPointerTarget: true);
        // Keep visible windows in their current placement. SW_RESTORE also
        // unmaximizes an already maximized window, which can unexpectedly
        // resize it just because ELA is sending a key to it.
        if (IsIconic(handle)) ShowWindow(handle, 9 /* SW_RESTORE */);
        if (!SetForegroundWindow(handle))
            throw new InvalidOperationException("Windows hat den Fokuswechsel zu diesem Fenster verweigert.");
        Thread.Sleep(120);
        if (GetForegroundWindow() != handle)
            throw new InvalidOperationException("Das Zielfenster ist nicht aktiv geworden. Bitte wähle es selbst aus und versuche es erneut.");
        return $"Fenster aktiviert: {ReadWindowTitle(handle)}";
    }

    public static string GetApplication(int windowId) => GetProcessName(GetAllowedWindow(windowId));

    public static string Click(int windowId, int x, int y, string button, int clickCount = 1)
    {
        var handle = GetAllowedWindow(windowId, allowDesktopPointerTarget: true);
        Activate(windowId);
        if (!TryGetBounds(handle, out var rect)) throw new InvalidOperationException("Das Zielfenster ist nicht verfügbar.");
        var point = ToScreenPoint(rect, x, y);
        MovePointer(point.X, point.Y);
        var isRight = string.Equals(button, "right", StringComparison.OrdinalIgnoreCase);
        var count = Math.Clamp(clickCount, 1, 2);
        for (var i = 0; i < count; i++)
        {
            SendMouse(isRight ? 0x0008u : 0x0002u);
            SendMouse(isRight ? 0x0010u : 0x0004u);
            if (i + 1 < count) Thread.Sleep(70);
        }
        return $"{(isRight ? "Rechts" : "Links")}klick{(count == 2 ? " (Doppelklick)" : "")} bei {x},{y} im Fenster „{ReadWindowTitle(handle)}“.";
    }

    public static string DoubleClickDesktopIcon(string requestedName)
    {
        var icon = FindDesktopIcon(requestedName);
        if (icon is null)
            throw new InvalidOperationException($"Das Desktop-Symbol „{requestedName}“ wurde nicht gefunden. Erkannte Symbole: {string.Join(", ", ListDesktopIconNames())}");

        var bounds = icon.Current.BoundingRectangle;
        if (bounds.IsEmpty || bounds.Width < 4 || bounds.Height < 4)
            throw new InvalidOperationException($"Windows hat für „{requestedName}“ keine gültige Symbolposition geliefert.");

        var x = (int)Math.Round(bounds.Left + bounds.Width / 2);
        var y = (int)Math.Round(bounds.Top + bounds.Height / 2);
        var desktop = FindWindow("Progman", "Program Manager");
        if (desktop == IntPtr.Zero) throw new InvalidOperationException("Der Windows-Desktop wurde nicht gefunden.");

        // Move ELA out of the way so the real desktop item receives the mouse input.
        var elaHandle = System.Windows.Application.Current?.MainWindow is { } mainWindow
            ? new System.Windows.Interop.WindowInteropHelper(mainWindow).Handle
            : IntPtr.Zero;
        var opened = false;
        try
        {
            if (elaHandle != IntPtr.Zero) ShowWindow(elaHandle, 6 /* SW_MINIMIZE */);
            ShowWindow(desktop, 9 /* SW_RESTORE */);
            _ = SetForegroundWindow(desktop);
            Thread.Sleep(350);
            if (GetForegroundWindow() != desktop)
                throw new InvalidOperationException("Windows konnte den Desktop nicht in den Vordergrund holen; der Doppelklick wurde nicht ausgeführt.");

            MovePointerSmoothly(x, y, 36, 35);
            Thread.Sleep(80);
            SendMouse(0x0002);
            SendMouse(0x0004);
            Thread.Sleep(85);
            SendMouse(0x0002);
            SendMouse(0x0004);
            opened = WaitForRecycleBinWindow(TimeSpan.FromSeconds(4));
            if (!opened && icon.TryGetCurrentPattern(InvokePattern.Pattern, out var invokePattern))
            {
                ((InvokePattern)invokePattern).Invoke();
                opened = WaitForRecycleBinWindow(TimeSpan.FromSeconds(4));
            }
            if (!opened && icon.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var selectionPattern))
            {
                ((SelectionItemPattern)selectionPattern).Select();
                _ = SetForegroundWindow(desktop);
                try { icon.SetFocus(); } catch (InvalidOperationException) { }
                Send(new[] { VirtualKeyInput(0x0D, false), VirtualKeyInput(0x0D, true) });
                opened = WaitForRecycleBinWindow(TimeSpan.FromSeconds(4));
            }
        }
        finally
        {
            if (elaHandle != IntPtr.Zero) ShowWindow(elaHandle, 9 /* SW_RESTORE */);
        }
        if (!opened)
            throw new InvalidOperationException($"Der Doppelklick auf „{ReadElementName(icon)}“ wurde an dessen Symbolposition gesendet, aber Windows hat kein geöffnetes Papierkorb-Fenster gemeldet.");
        return $"Windows hat das Papierkorb-Fenster nach dem sichtbaren Mausweg und Doppelklick auf das Desktop-Symbol „{ReadElementName(icon)}“ geöffnet (Symbolposition {x},{y}).";
    }

    private static AutomationElement? FindDesktopIcon(string requestedName)
    {
        var normalized = NormalizeIconName(requestedName);
        foreach (var view in FindDesktopShellViews())
        {
            try
            {
                var root = AutomationElement.FromHandle(view);
                var elements = root.FindAll(TreeScope.Descendants, Condition.TrueCondition);
                foreach (AutomationElement element in elements)
                {
                    try
                    {
                        if (NormalizeIconName(element.Current.Name) == normalized && !element.Current.BoundingRectangle.IsEmpty)
                            return element;
                    }
                    catch (ElementNotAvailableException) { }
                }
            }
            catch (ElementNotAvailableException) { }
        }
        return null;
    }

    private static IReadOnlyList<string> ListDesktopIconNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var view in FindDesktopShellViews())
        {
            try
            {
                var elements = AutomationElement.FromHandle(view).FindAll(TreeScope.Descendants, Condition.TrueCondition);
                foreach (AutomationElement element in elements)
                {
                    try
                    {
                        var name = element.Current.Name;
                        if (!string.IsNullOrWhiteSpace(name) && !element.Current.BoundingRectangle.IsEmpty) names.Add(name);
                    }
                    catch (ElementNotAvailableException) { }
                }
            }
            catch (ElementNotAvailableException) { }
        }
        return names.Take(30).ToArray();
    }

    private static IEnumerable<IntPtr> FindDesktopShellViews()
    {
        var seen = new HashSet<IntPtr>();
        var progman = FindWindow("Progman", "Program Manager");
        var shellView = FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
        if (shellView != IntPtr.Zero && seen.Add(shellView)) yield return shellView;

        var worker = IntPtr.Zero;
        while ((worker = FindWindowEx(IntPtr.Zero, worker, "WorkerW", null)) != IntPtr.Zero)
        {
            shellView = FindWindowEx(worker, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (shellView != IntPtr.Zero && seen.Add(shellView)) yield return shellView;
        }
    }

    private static string NormalizeIconName(string? name)
    {
        var value = (name ?? string.Empty).Trim().ToLowerInvariant();
        return value switch
        {
            "mülleimer" or "recycle bin" or "recyclebin" => "papierkorb",
            _ => value
        };
    }

    private static string ReadElementName(AutomationElement element)
    {
        try { return element.Current.Name; }
        catch (ElementNotAvailableException) { return "Desktop-Symbol"; }
    }

    private static void MovePointerSmoothly(int targetX, int targetY, int steps, int delayMilliseconds)
    {
        var start = GetCursorPos(out var position) ? position : new POINT { X = targetX, Y = targetY };
        for (var i = 1; i <= steps; i++)
        {
            var t = i / (double)steps;
            var eased = t * t * (3 - 2 * t);
            MovePointer((int)Math.Round(start.X + (targetX - start.X) * eased),
                (int)Math.Round(start.Y + (targetY - start.Y) * eased));
            Thread.Sleep(delayMilliseconds);
        }
    }

    private static bool WaitForRecycleBinWindow(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        do
        {
            var found = false;
            EnumWindows((handle, _) =>
            {
                if (!IsWindowVisible(handle)) return true;
                var title = ReadWindowTitle(handle);
                if (GetProcessName(handle).Equals("explorer", StringComparison.OrdinalIgnoreCase) &&
                    (title.Contains("Papierkorb", StringComparison.OrdinalIgnoreCase) || title.Contains("Recycle Bin", StringComparison.OrdinalIgnoreCase)))
                {
                    found = true;
                    return false;
                }
                return true;
            }, IntPtr.Zero);
            if (found) return true;
            Thread.Sleep(200);
        } while (DateTime.UtcNow < deadline);
        return false;
    }

    public static string MovePointerTo(int windowId, int x, int y)
    {
        var handle = GetAllowedWindow(windowId, allowDesktopPointerTarget: true);
        Activate(windowId);
        if (!TryGetBounds(handle, out var rect)) throw new InvalidOperationException("Das Zielfenster ist nicht verfügbar.");
        var point = ToScreenPoint(rect, x, y);
        MovePointer(point.X, point.Y);
        return $"Der Mauszeiger wurde bei {x},{y} im Fenster „{ReadWindowTitle(handle)}“ positioniert. Es wurde nichts angeklickt.";
    }

    public static string Drag(int windowId, int startX, int startY, int endX, int endY)
    {
        var handle = GetAllowedWindow(windowId);
        Activate(windowId);
        if (!TryGetBounds(handle, out var rect)) throw new InvalidOperationException("Das Zielfenster ist nicht verfügbar.");
        var start = ToScreenPoint(rect, startX, startY);
        var end = ToScreenPoint(rect, endX, endY);
        MovePointer(start.X, start.Y);
        SendMouse(0x0002);
        var steps = 16;
        for (var i = 1; i <= steps; i++)
        {
            var x = start.X + (end.X - start.X) * i / steps;
            var y = start.Y + (end.Y - start.Y) * i / steps;
            SendMouse(0x0001 | 0x8000 | 0x4000, x, y);
            Thread.Sleep(12);
        }
        SendMouse(0x0004);
        return $"Mausbewegung im Fenster „{ReadWindowTitle(handle)}“ ausgeführt.";
    }

    public static string TypeText(int windowId, string text)
    {
        if (string.IsNullOrEmpty(text) || text.Length > MaxTextLength)
            throw new InvalidOperationException($"Text muss zwischen 1 und {MaxTextLength} Zeichen enthalten.");
        var handle = GetAllowedWindow(windowId);
        Activate(windowId);
        var focused = AutomationElement.FocusedElement;
        if (focused is not null && focused.Current.IsPassword)
            throw new InvalidOperationException("ELA tippt keine Passwörter oder Eingaben in ein Passwortfeld ein.");

        var inputs = new List<INPUT>(text.Length * 2);
        foreach (var character in text)
        {
            inputs.Add(KeyboardInput(0, character, 0x0004));
            inputs.Add(KeyboardInput(0, character, 0x0004 | 0x0002));
        }
        Send(inputs);
        return $"Text mit {text.Length} Zeichen in „{ReadWindowTitle(handle)}“ eingegeben.";
    }

    public static string PressKey(int windowId, string key)
    {
        var handle = GetAllowedWindow(windowId);
        var normalized = (key ?? string.Empty).Trim().Replace(" ", string.Empty, StringComparison.Ordinal).ToUpperInvariant();
        if (normalized.Length == 0 || normalized.Contains("WIN", StringComparison.Ordinal) || normalized.Contains("META", StringComparison.Ordinal))
            throw new InvalidOperationException("Diese Tastenkombination ist nicht erlaubt.");
        if (normalized == "DELETE" && GetProcessName(handle).Equals("explorer", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Dateien im Explorer bitte über eine konkrete ELA-Löschanfrage löschen, damit der Dateischutz greift.");

        var pieces = normalized.Split('+');
        if (pieces.Length > 3 || pieces.Any(piece => piece is "CTRL" or "CONTROL") && pieces.Length < 2)
            throw new InvalidOperationException("Die Tastenkombination ist ungültig.");
        var modifiers = pieces.Take(pieces.Length - 1).ToArray();
        var keyName = pieces[^1];
        if (!VirtualKeys.TryGetValue(keyName, out var virtualKey) && keyName.Length == 1 && char.IsLetterOrDigit(keyName[0]))
            virtualKey = keyName[0];
        if (keyName.Length == 2 && keyName[0] == 'F' && int.TryParse(keyName[1..], out var functionNumber) && functionNumber is >= 1 and <= 12)
            virtualKey = (ushort)(0x70 + functionNumber - 1);
        else if (!VirtualKeys.ContainsKey(keyName) && !(keyName.Length == 1 && char.IsLetterOrDigit(keyName[0])))
            throw new InvalidOperationException("Diese Taste ist nicht freigegeben.");

        var modifierKeys = new List<ushort>();
        foreach (var modifier in modifiers)
        {
            var keyCode = modifier switch { "CTRL" or "CONTROL" => (ushort)0x11, "SHIFT" => (ushort)0x10, "ALT" => (ushort)0x12, _ => (ushort)0 };
            if (keyCode == 0) throw new InvalidOperationException("Diese Tastenkombination ist nicht freigegeben.");
            modifierKeys.Add(keyCode);
        }
        Activate(windowId);
        var inputs = new List<INPUT>();
        foreach (var modifier in modifierKeys) inputs.Add(VirtualKeyInput(modifier, false));
        inputs.Add(VirtualKeyInput(virtualKey, false));
        inputs.Add(VirtualKeyInput(virtualKey, true));
        foreach (var modifier in modifierKeys.AsEnumerable().Reverse()) inputs.Add(VirtualKeyInput(modifier, true));
        Send(inputs);
        return $"Taste {normalized} an „{ReadWindowTitle(handle)}“ gesendet.";
    }

    public static string Scroll(int windowId, int x, int y, int amount)
    {
        var handle = GetAllowedWindow(windowId);
        Activate(windowId);
        if (!TryGetBounds(handle, out var rect)) throw new InvalidOperationException("Das Zielfenster ist nicht verfügbar.");
        var point = ToScreenPoint(rect, x, y);
        MovePointer(point.X, point.Y);
        SendMouse(0x0800, mouseData: unchecked((uint)(amount * 120)));
        return $"Im Fenster „{ReadWindowTitle(handle)}“ gescrollt.";
    }

    public static IReadOnlyList<string> GetPathHints(int windowId)
    {
        var handle = GetAllowedWindow(windowId);
        var hints = new List<string> { ReadWindowTitle(handle) };
        try
        {
            var root = AutomationElement.FromHandle(handle);
            var stack = new Stack<AutomationElement>();
            stack.Push(root);
            var visited = 0;
            while (stack.Count > 0 && visited++ < 180)
            {
                var current = stack.Pop();
                try
                {
                    if (!current.Current.IsPassword)
                    {
                        var name = current.Current.Name;
                        if (!string.IsNullOrWhiteSpace(name)) hints.Add(name);
                        if (current.TryGetCurrentPattern(ValuePattern.Pattern, out var valuePattern))
                        {
                            var value = ((ValuePattern)valuePattern).Current.Value;
                            if (!string.IsNullOrWhiteSpace(value)) hints.Add(value);
                        }
                    }
                    var child = TreeWalker.ControlViewWalker.GetFirstChild(current);
                    while (child is not null)
                    {
                        stack.Push(child);
                        child = TreeWalker.ControlViewWalker.GetNextSibling(child);
                    }
                }
                catch (ElementNotAvailableException) { }
            }
        }
        catch (ElementNotAvailableException) { }
        return hints;
    }

    public static string GetBrowserAddressBarValue(int windowId)
    {
        var handle = GetAllowedWindow(windowId);
        try
        {
            var root = AutomationElement.FromHandle(handle);
            var fields = root.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit));
            foreach (AutomationElement field in fields)
            {
                try
                {
                    var name = field.Current.Name;
                    if (!name.Contains("address", StringComparison.OrdinalIgnoreCase) &&
                        !name.Contains("adress", StringComparison.OrdinalIgnoreCase) &&
                        !name.Contains("url", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (field.TryGetCurrentPattern(ValuePattern.Pattern, out var valuePattern))
                        return ((ValuePattern)valuePattern).Current.Value ?? string.Empty;
                }
                catch (ElementNotAvailableException) { }
            }
        }
        catch (ElementNotAvailableException) { }
        return string.Empty;
    }

    public static string GetElementNameAt(int windowId, int x, int y)
    {
        var handle = GetAllowedWindow(windowId, allowDesktopPointerTarget: true);
        if (!TryGetBounds(handle, out var rect)) return string.Empty;
        var point = ToScreenPoint(rect, x, y);
        try { return AutomationElement.FromPoint(new System.Windows.Point(point.X, point.Y)).Current.Name ?? string.Empty; }
        catch (ElementNotAvailableException) { return string.Empty; }
    }

    private static string DescribeWindow(IntPtr handle)
    {
        var builder = new StringBuilder();
        var title = ReadWindowTitle(handle);
        builder.Append("Aktives Zielfenster: ").Append(title).Append(" | App: ").AppendLine(GetProcessName(handle));
        if (TryGetBounds(handle, out var rect))
            builder.Append("Fenstergröße: ").Append(rect.Width).Append("×").Append(rect.Height).AppendLine(" px. Koordinaten für Klick und Ziehen sind normalisiert von 0 bis 1000.");

        try
        {
            var root = AutomationElement.FromHandle(handle);
            var stack = new Stack<AutomationElement>();
            stack.Push(root);
            var outputCount = 0;
            while (stack.Count > 0 && outputCount < MaxObservedElements)
            {
                var element = stack.Pop();
                try
                {
                    var current = element.Current;
                    var name = current.Name;
                    var controlType = current.ControlType?.ProgrammaticName?.Replace("ControlType.", string.Empty, StringComparison.Ordinal) ?? "Element";
                    var isPassword = current.IsPassword;
                    string? value = null;
                    if (!isPassword && element.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern))
                        value = ((ValuePattern)pattern).Current.Value;
                    var elementRect = current.BoundingRectangle;
                    if (!string.IsNullOrWhiteSpace(name) || !string.IsNullOrWhiteSpace(value))
                    {
                        builder.Append("• ").Append(controlType).Append(": ").Append(isPassword ? "[Passwortfeld verborgen]" : Short(name, 100));
                        if (!string.IsNullOrWhiteSpace(value) && !string.Equals(value, name, StringComparison.Ordinal))
                            builder.Append(" | Wert: ").Append(Short(value, 180));
                        if (!elementRect.IsEmpty && TryGetBounds(handle, out var windowRect))
                        {
                            builder.Append(" | Bereich ").Append(ToNormalized(elementRect.Left, elementRect.Top, windowRect))
                                .Append("–").Append(ToNormalized(elementRect.Right, elementRect.Bottom, windowRect));
                        }
                        builder.AppendLine();
                        outputCount++;
                    }
                    var child = TreeWalker.ControlViewWalker.GetFirstChild(element);
                    while (child is not null)
                    {
                        stack.Push(child);
                        child = TreeWalker.ControlViewWalker.GetNextSibling(child);
                    }
                }
                catch (ElementNotAvailableException) { }
            }
        }
        catch (ElementNotAvailableException) { builder.AppendLine("UI-Automation-Daten sind für dieses Fenster nicht verfügbar."); }

        return builder.Length > 16000 ? builder.ToString(0, 16000) : builder.ToString();
    }

    private static Bitmap ScaleForVision(Bitmap source, int maxSize)
    {
        var scale = Math.Min(1.0, maxSize / (double)Math.Max(source.Width, source.Height));
        if (scale >= 1) return (Bitmap)source.Clone();
        var bitmap = new Bitmap(Math.Max(1, (int)(source.Width * scale)), Math.Max(1, (int)(source.Height * scale)), PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
        graphics.DrawImage(source, 0, 0, bitmap.Width, bitmap.Height);
        return bitmap;
    }

    private static string ToNormalized(double screenX, double screenY, RECT rect) =>
        $"{Math.Clamp((int)Math.Round((screenX - rect.Left) * 1000 / rect.Width), 0, 1000)},{Math.Clamp((int)Math.Round((screenY - rect.Top) * 1000 / rect.Height), 0, 1000)}";

    private static Point ToScreenPoint(RECT rect, int x, int y)
        => ElaComputerControlMath.ToScreenPoint(rect.Left, rect.Top, rect.Width, rect.Height, x, y);

    private static void MovePointer(int x, int y) => SendMouse(0x0001 | 0x8000 | 0x4000, x, y);

    private static void SendMouse(uint flags, int x = 0, int y = 0, uint mouseData = 0) =>
        Send(new[] { new INPUT { Type = 0, Union = new InputUnion { Mouse = new MOUSEINPUT
        {
            Dx = (flags & 0x8000u) != 0 ? NormalizeAbsoluteX(x) : 0,
            Dy = (flags & 0x8000u) != 0 ? NormalizeAbsoluteY(y) : 0,
            MouseData = mouseData, Flags = flags, Time = 0, ExtraInfo = UIntPtr.Zero
        } } } });

    private static int NormalizeAbsoluteX(int x) => Math.Clamp((x - GetSystemMetrics(76)) * 65535 / Math.Max(1, GetSystemMetrics(78) - 1), 0, 65535);
    private static int NormalizeAbsoluteY(int y) => Math.Clamp((y - GetSystemMetrics(77)) * 65535 / Math.Max(1, GetSystemMetrics(79) - 1), 0, 65535);

    private static INPUT VirtualKeyInput(ushort key, bool keyUp) => KeyboardInput(key, (char)0, keyUp ? 0x0002u : 0u);
    private static INPUT KeyboardInput(ushort virtualKey, char scanCode, uint flags) => new()
    {
        Type = 1,
        Union = new InputUnion { Keyboard = new KEYBDINPUT { VirtualKey = virtualKey, ScanCode = scanCode, Flags = flags, Time = 0, ExtraInfo = UIntPtr.Zero } }
    };

    private static void Send(IReadOnlyCollection<INPUT> inputs)
    {
        var array = inputs.ToArray();
        if (array.Length == 0) return;
        var sent = SendInput((uint)array.Length, array, Marshal.SizeOf<INPUT>());
        if (sent != array.Length) throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows hat nicht alle Tastatur- oder Mausereignisse angenommen.");
    }

    private static IntPtr GetAllowedWindow(int windowId, bool allowDesktopPointerTarget = false)
    {
        var handle = new IntPtr(windowId);
        if (!IsWindow(handle)) throw new InvalidOperationException("Das angeforderte Fenster ist nicht mehr verfügbar. Bitte Fensterübersicht neu laden.");
        var isDesktop = IsDesktopWindow(handle);
        if (!IsWindowVisible(handle) && !(isDesktop && allowDesktopPointerTarget))
            throw new InvalidOperationException("Das angeforderte Fenster ist ausgeblendet oder nicht mehr verfügbar. Bitte Fensterübersicht neu laden.");
        var processName = GetProcessName(handle);
        if (DeniedProcesses.Contains(processName)) throw new InvalidOperationException("ELA darf dieses geschützte oder sicherheitsrelevante Fenster nicht steuern.");
        if (isDesktop && !allowDesktopPointerTarget)
            throw new InvalidOperationException("Auf dem Windows-Desktop sind nur Beobachten und reine Mauszeigerbewegungen erlaubt; Klicken, Ziehen und Tastatureingaben sind dort gesperrt.");
        return handle;
    }

    private static bool IsDesktopWindow(IntPtr handle) =>
        handle == FindWindow("Progman", "Program Manager") ||
        (GetProcessName(handle).Equals("explorer", StringComparison.OrdinalIgnoreCase) &&
         ReadWindowTitle(handle).Equals("Program Manager", StringComparison.OrdinalIgnoreCase));

    private static string GetProcessName(IntPtr handle)
    {
        GetWindowThreadProcessId(handle, out var processId);
        try { return Process.GetProcessById((int)processId).ProcessName; }
        catch { return "unbekannt"; }
    }

    private static string ReadWindowTitle(IntPtr handle)
    {
        var length = GetWindowTextLength(handle);
        var buffer = new StringBuilder(Math.Max(2, Math.Min(length + 1, 512)));
        _ = GetWindowText(handle, buffer, buffer.Capacity);
        return buffer.ToString();
    }

    private static bool TryGetBounds(IntPtr handle, out RECT rect)
    {
        if (!GetWindowRect(handle, out rect)) return false;
        return rect.Width > 0 && rect.Height > 0;
    }

    private static string Short(string? text, int limit) => string.IsNullOrWhiteSpace(text) ? "" : text.Length <= limit ? text : text[..limit] + "…";

    private static bool EnumWindows(EnumWindowsProc callback, IntPtr lParam) { return EnumWindowsNative(callback, lParam); }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; public int Width => Right - Left; public int Height => Bottom - Top; }
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct INPUT { public uint Type; public InputUnion Union; }
    [StructLayout(LayoutKind.Explicit)] private struct InputUnion { [FieldOffset(0)] public MOUSEINPUT Mouse; [FieldOffset(0)] public KEYBDINPUT Keyboard; }
    [StructLayout(LayoutKind.Sequential)] private struct MOUSEINPUT { public int Dx, Dy; public uint MouseData, Flags, Time; public UIntPtr ExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] private struct KEYBDINPUT { public ushort VirtualKey; public char ScanCode; public uint Flags, Time; public UIntPtr ExtraInfo; }

    [DllImport("user32.dll", EntryPoint = "EnumWindows", SetLastError = true)] private static extern bool EnumWindowsNative(EnumWindowsProc callback, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", SetLastError = true)] private static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string className, string? windowName);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string className, string? windowName);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int count);
    [DllImport("user32.dll")] private static extern int GetWindowTextLength(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, INPUT[] inputs, int size);
}
