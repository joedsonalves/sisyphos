using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

using Sisyphos.Core.Hand;

namespace Sisyphos.Windows;

/// <summary>
/// The hand: clicks inside a named window, by the control's own name where it can.
/// </summary>
/// <remarks>
/// ⚠️ <b>Order of precision, not of permission.</b> By the control's name first, because that
/// survives a different resolution, a different DPI, a different theme and a window the operator
/// dragged. A point measured from the window's corner second, because it survives the window
/// moving and nothing else. And an absolute screen coordinate never — that one is not a fallback,
/// it is a different action: clicking wherever that spot happens to be, which at 3am is whatever
/// the operator left open.
///
/// ⚠️ <b>The image route from the design is not built, and saying so is better than a stub.</b>
/// Template matching inside a window needs an imaging dependency and real tuning, and a version
/// that "usually finds it" would click the wrong thing quietly. When a control has no name, this
/// says so and the operator gets a button to click instead.
///
/// ⚠️ <b>Every act is bracketed by a screenshot.</b> Not for the operator's audit — for the agent.
/// A click that did not do what it thought is indistinguishable from one that did, unless somebody
/// looked, and at night nobody is looking.
/// </remarks>
public sealed partial class WindowsDesktopHand : IDesktopHand
{
    private const uint BM_CLICK = 0x00F5;
    private const uint WM_LBUTTONDOWN = 0x0201;
    private const uint WM_LBUTTONUP = 0x0202;

    public HandResult Click(HandTarget target, string capturesDirectory)
    {
        if (Find(target.WindowTitle) is not { } window)
        {
            return HandResult.Refused(
                $"No window is called '{target.WindowTitle}'. The hand only ever acts inside a named " +
                "window, so there is nothing to aim at.");
        }

        var before = Capture(window, capturesDirectory, "before");

        // 1. By name. The control's own text, inside this window and no other.
        if (!string.IsNullOrWhiteSpace(target.ElementName))
        {
            if (ChildNamed(window, target.ElementName) is { } control)
            {
                Win32.PostMessageW(control, BM_CLICK, 0, 0);
                Thread.Sleep(400);

                // ⚠️ A dialog that answered is a dialog that closed, so there is nothing left to
                // photograph — and that absence is the evidence, not a missing one. Saying "the
                // window is gone" is a fact about the click; leaving the field empty would read as
                // a screenshot that failed.
                var gone = !Win32.IsWindow(window.Handle);

                return new HandResult(
                    true,
                    HowItFound.ByName,
                    $"Clicked '{target.ElementName}' in '{window.Title}' by name." +
                    (gone ? " The window closed, which is what a dialog looks like when it answered." : string.Empty),
                    before,
                    gone ? string.Empty : Capture(window, capturesDirectory, "after"));
            }

            // Named but not found: the operator gets told what IS in there, because "not found" on
            // its own sends an agent guessing, and a guessing hand is the one that clicks wrongly.
            var names = WhatIsInThere(target.WindowTitle);
            return new HandResult(
                false,
                HowItFound.NotFound,
                $"'{target.ElementName}' is not in '{window.Title}'. What is: " +
                (names.Count == 0 ? "nothing with a name." : string.Join(", ", names.Take(15))),
                before,
                Capture(window, capturesDirectory, "after"));
        }

        // 2. A point measured from the window's corner. Last resort, and only inside the window.
        if (target is { RelativeX: { } x, RelativeY: { } y })
        {
            if (!Win32.GetWindowRect(window.Handle, out var rect))
            {
                return HandResult.Refused("The window's position could not be read, so there is nothing to measure from.");
            }

            var width = rect.Right - rect.Left;
            var height = rect.Bottom - rect.Top;

            // ⚠️ Inside, or refused. A point outside the window is an absolute screen coordinate
            // wearing a relative one's clothes, and that is the one thing this design does not do.
            if (x < 0 || y < 0 || x >= width || y >= height)
            {
                return HandResult.Refused(
                    $"({x}, {y}) is outside '{window.Title}', which is {width}x{height}. A point outside " +
                    "the window is an absolute screen coordinate in disguise, and the hand does not use those.");
            }

            var packed = (nint)((y << 16) | (x & 0xFFFF));
            Win32.PostMessageW(window.Handle, WM_LBUTTONDOWN, 1, packed);
            Win32.PostMessageW(window.Handle, WM_LBUTTONUP, 0, packed);
            Thread.Sleep(400);

            return new HandResult(
                true,
                HowItFound.RelativeToTheWindow,
                $"Clicked ({x}, {y}) measured from the corner of '{window.Title}'.",
                before,
                Capture(window, capturesDirectory, "after"));
        }

        return HandResult.Refused(
            "Nothing was named and no point was given. The hand needs one or the other, and prefers the name.");
    }

    /// <summary>Every named control inside a window, so an agent does not have to guess.</summary>
    public IReadOnlyList<string> WhatIsInThere(string windowTitle)
    {
        if (Find(windowTitle) is not { } window)
        {
            return [];
        }

        var names = new List<string>();

        Win32.EnumChildWindowsProc callback = (child, _) =>
        {
            var text = Win32.TitleOf(child);
            if (text.Length > 0 && !names.Contains(text))
            {
                names.Add(text);
            }

            return true;
        };

        Win32.EnumChildWindows(window.Handle, callback, 0);
        GC.KeepAlive(callback);
        return names;
    }

    private static Core.Launch.ChairWindow? Find(string title) =>
        new WindowsChairWindows().Find(title)
            .FirstOrDefault(w => string.Equals(w.Title, title, StringComparison.Ordinal))
        ?? new WindowsChairWindows().Find(title).FirstOrDefault();

    private static nint ChildNamed(Core.Launch.ChairWindow window, string name)
    {
        nint found = 0;

        Win32.EnumChildWindowsProc callback = (child, _) =>
        {
            // Exact first, then the ampersand-stripped form: Windows buttons carry their accelerator
            // as "&Yes", and an agent reading the screen sees "Yes".
            var text = Win32.TitleOf(child);
            var plain = text.Replace("&", string.Empty, StringComparison.Ordinal);

            if (string.Equals(text, name, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(plain, name, StringComparison.OrdinalIgnoreCase))
            {
                found = child;
                return false;
            }

            return true;
        };

        Win32.EnumChildWindows(window.Handle, callback, 0);
        GC.KeepAlive(callback);
        return found;
    }

    /// <summary>Photographs the window, not the screen.</summary>
    /// <remarks>
    /// The window rather than the whole desktop, because the whole desktop is the operator's private
    /// screen and this file goes into a folder the pair can read. What the hand is allowed to see is
    /// what it is allowed to act in.
    /// </remarks>
    private static string Capture(Core.Launch.ChairWindow window, string directory, string moment)
    {
        try
        {
            if (!Win32.GetWindowRect(window.Handle, out var rect))
            {
                return string.Empty;
            }

            var width = rect.Right - rect.Left;
            var height = rect.Bottom - rect.Top;

            if (width <= 0 || height <= 0)
            {
                return string.Empty;
            }

            Directory.CreateDirectory(directory);
            var file = Path.Combine(directory, $"{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{moment}.png");

            using var bitmap = new Bitmap(width, height);
            using var graphics = Graphics.FromImage(bitmap);
            graphics.CopyFromScreen(rect.Left, rect.Top, 0, 0, new Size(width, height));
            bitmap.Save(file, ImageFormat.Png);

            return file;
        }
        catch (Exception e) when (e is ExternalException or IOException or ArgumentException)
        {
            // A screenshot that could not be taken must not stop the click. The log says it is
            // missing, which is itself worth knowing.
            return string.Empty;
        }
    }
}
