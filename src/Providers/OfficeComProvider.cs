using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace CustomTouchpad;

internal sealed class OfficeComProvider : ISystemCommandProvider
{
    private static readonly Regex MacroNameRegex = new(@"^[A-Za-z0-9_.!]{1,128}$", RegexOptions.Compiled);

    private static readonly SystemCommandInfo[] CommandList = new SystemCommandInfo[]
    {
        new(
            "office.ppt.start",
            "Office",
            "Start PowerPoint slideshow",
            "Starts the PowerPoint slideshow.",
            Array.Empty<SystemCommandParam>()),

        new(
            "office.ppt.next",
            "Office",
            "Next slide",
            "Advances to the next PowerPoint slide.",
            Array.Empty<SystemCommandParam>()),

        new(
            "office.ppt.previous",
            "Office",
            "Previous slide",
            "Goes back to the previous PowerPoint slide.",
            Array.Empty<SystemCommandParam>()),

        new(
            "office.ppt.end",
            "Office",
            "End PowerPoint slideshow",
            "Ends the PowerPoint slideshow.",
            Array.Empty<SystemCommandParam>()),

        new(
            "office.excel.writeCell",
            "Office",
            "Write to active Excel cell",
            "Writes text into the active Excel cell.",
            new[]
            {
                new SystemCommandParam("text", "Text", "text", Required: true)
            }),

        new(
            "office.excel.runMacro",
            "Office",
            "Run Excel macro",
            "Runs the named macro in the active Excel workbook.",
            new[]
            {
                new SystemCommandParam("name", "Macro name", "text", Required: true)
            }),

        new(
            "office.word.insertText",
            "Office",
            "Insert text in Word document",
            "Inserts text at the cursor in the active Word document.",
            new[]
            {
                new SystemCommandParam("text", "Text", "text", Required: true)
            }),

        new(
            "office.save",
            "Office",
            "Save active Office document",
            "Saves the active Word, Excel, or PowerPoint document.",
            new[]
            {
                new SystemCommandParam(
                    "app",
                    "App",
                    "choice",
                    Required: true,
                    Choices: new[] { "word", "excel", "powerpoint" })
            })
    };

    public IReadOnlyList<SystemCommandInfo> Commands => CommandList;

    public async Task<AutomationActionResult> ExecuteAsync(SystemCommandCall call, CancellationToken token)
    {
        if (token.IsCancellationRequested)
        {
            return new AutomationActionResult(AutomationStatus.Cancelled, "Operation cancelled.", Sent: false);
        }

        var tcs = new TaskCompletionSource<AutomationActionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool comCallStarted = false;

        using var registration = token.Register(() =>
        {
            if (!Volatile.Read(ref comCallStarted))
            {
                tcs.TrySetResult(new AutomationActionResult(AutomationStatus.Cancelled, "Operation cancelled.", Sent: false));
            }
        });

        var thread = new Thread(() =>
        {
            IMessageFilter? oldFilter = null;
            int filterHr = -1;
            try
            {
                filterHr = CoRegisterMessageFilter(new RetryFilter(), out oldFilter);

                if (token.IsCancellationRequested)
                {
                    tcs.TrySetResult(new AutomationActionResult(AutomationStatus.Cancelled, "Operation cancelled.", Sent: false));
                    return;
                }

                Volatile.Write(ref comCallStarted, true);

                var result = ExecuteCore(call);
                tcs.TrySetResult(result);
            }
            catch (Exception ex)
            {
                tcs.TrySetResult(new AutomationActionResult(
                    AutomationStatus.Uncertain,
                    "Unexpected error during Office operation (state may be uncertain): " + ex.Message,
                    Sent: false));
            }
            finally
            {
                if (filterHr == 0)
                {
                    CoRegisterMessageFilter(null, out _);
                }
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Name = "OfficeCom";
        thread.Start();

        var timeoutTask = Task.Delay(15000);
        var completedTask = await Task.WhenAny(tcs.Task, timeoutTask).ConfigureAwait(false);

        if (completedTask == timeoutTask && !tcs.Task.IsCompleted)
        {
            tcs.TrySetResult(new AutomationActionResult(AutomationStatus.Failed, "Office did not respond (15s).", Sent: false));
        }

        return await tcs.Task.ConfigureAwait(false);
    }

    private static AutomationActionResult ExecuteCore(SystemCommandCall call)
    {
        return call.Id switch
        {
            "office.ppt.start" => StartPresentation(),
            "office.ppt.next" => StepPresentation(isNext: true),
            "office.ppt.previous" => StepPresentation(isNext: false),
            "office.ppt.end" => EndPresentation(),
            "office.excel.writeCell" => WriteExcelCell(GetArg(call, "text")),
            "office.excel.runMacro" => RunExcelMacro(GetArg(call, "name")),
            "office.word.insertText" => InsertWordText(GetArg(call, "text")),
            "office.save" => SaveActiveDocument(GetArg(call, "app")),
            _ => new AutomationActionResult(AutomationStatus.Failed, $"Bilinmeyen Office komutu: {call.Id}", Sent: false)
        };
    }

    private static AutomationActionResult StartPresentation()
    {
        const string appDisplayName = "PowerPoint";
        var connectResult = TryGetActiveOfficeObject("PowerPoint.Application", appDisplayName, out object? rawApp);
        if (connectResult != null) return connectResult;

        dynamic app = rawApp!;
        dynamic? presentations = null;
        dynamic? activePres = null;
        dynamic? settings = null;
        dynamic? windows = null;
        try
        {
            presentations = app.Presentations;
            if (presentations is null || presentations.Count == 0)
                return new AutomationActionResult(AutomationStatus.Failed, "No open presentation.", Sent: false);

            activePres = app.ActivePresentation;
            if (activePres is null)
                return new AutomationActionResult(AutomationStatus.Failed, "No open presentation.", Sent: false);

            settings = activePres.SlideShowSettings;
            if (settings is null)
                return new AutomationActionResult(AutomationStatus.Failed, "Slideshow settings unavailable.", Sent: false);
            settings.Run();

            windows = app.SlideShowWindows;
            if (windows is not null && windows.Count > 0)
                return new AutomationActionResult(AutomationStatus.Verified, "Slideshow started.", Sent: true);

            return new AutomationActionResult(AutomationStatus.Dispatched, "Slideshow launched.", Sent: true);
        }
        catch (COMException ex) when (IsRetryOrRejected(ex))
        {
            return new AutomationActionResult(AutomationStatus.Failed, $"{appDisplayName} is busy or in cell/text edit mode; command was not sent.", Sent: false);
        }
        catch (Exception ex)
        {
            return new AutomationActionResult(AutomationStatus.Uncertain, $"Error running {appDisplayName} command (state may be uncertain): {ex.Message}", Sent: false);
        }
        finally
        {
            ReleaseComObject(windows);
            ReleaseComObject(settings);
            ReleaseComObject(activePres);
            ReleaseComObject(presentations);
            ReleaseComObject(app);
        }
    }

    private static AutomationActionResult StepPresentation(bool isNext)
    {
        const string appDisplayName = "PowerPoint";
        var connectResult = TryGetActiveOfficeObject("PowerPoint.Application", appDisplayName, out object? rawApp);
        if (connectResult != null) return connectResult;

        dynamic app = rawApp!;
        dynamic? windows = null;
        dynamic? window = null;
        dynamic? view = null;
        try
        {
            windows = app.SlideShowWindows;
            if (windows is null)
                return new AutomationActionResult(AutomationStatus.Failed, "Slideshow is not running.", Sent: false);
            if (windows.Count == 0)
                return new AutomationActionResult(AutomationStatus.Failed, "Slideshow is not running.", Sent: false);

            window = windows[1];
            if (window is null)
                return new AutomationActionResult(AutomationStatus.Failed, "Slideshow is not running.", Sent: false);
            view = window.View;
            if (view is null)
                return new AutomationActionResult(AutomationStatus.Failed, "Slideshow view unavailable.", Sent: false);
            int posBefore = (int)view.CurrentShowPosition;

            if (isNext)
                view.Next();
            else
                view.Previous();

            int posAfter = (int)view.CurrentShowPosition;
            if (posAfter != posBefore)
                return new AutomationActionResult(AutomationStatus.Verified, $"Slayt {posAfter}.", Sent: true);

            return new AutomationActionResult(AutomationStatus.Dispatched, "Command sent (may be an animation step).", Sent: true);
        }
        catch (COMException ex) when (IsRetryOrRejected(ex))
        {
            return new AutomationActionResult(AutomationStatus.Failed, $"{appDisplayName} is busy or in cell/text edit mode; command was not sent.", Sent: false);
        }
        catch (Exception ex)
        {
            return new AutomationActionResult(AutomationStatus.Uncertain, $"Error running {appDisplayName} command (state may be uncertain): {ex.Message}", Sent: false);
        }
        finally
        {
            ReleaseComObject(view);
            ReleaseComObject(window);
            ReleaseComObject(windows);
            ReleaseComObject(app);
        }
    }

    private static AutomationActionResult EndPresentation()
    {
        const string appDisplayName = "PowerPoint";
        var connectResult = TryGetActiveOfficeObject("PowerPoint.Application", appDisplayName, out object? rawApp);
        if (connectResult != null) return connectResult;

        dynamic app = rawApp!;
        dynamic? windows = null;
        dynamic? window = null;
        dynamic? view = null;
        try
        {
            windows = app.SlideShowWindows;
            if (windows is null)
                return new AutomationActionResult(AutomationStatus.Failed, "Slideshow is not running.", Sent: false);
            if (windows.Count == 0)
                return new AutomationActionResult(AutomationStatus.Failed, "Slideshow is not running.", Sent: false);

            window = windows[1];
            if (window is null)
                return new AutomationActionResult(AutomationStatus.Failed, "Slideshow is not running.", Sent: false);
            view = window.View;
            if (view is null)
                return new AutomationActionResult(AutomationStatus.Failed, "Slideshow view unavailable.", Sent: false);
            view.Exit();
            return new AutomationActionResult(AutomationStatus.Dispatched, "Slideshow ended.", Sent: true);
        }
        catch (COMException ex) when (IsRetryOrRejected(ex))
        {
            return new AutomationActionResult(AutomationStatus.Failed, $"{appDisplayName} is busy or in cell/text edit mode; command was not sent.", Sent: false);
        }
        catch (Exception ex)
        {
            return new AutomationActionResult(AutomationStatus.Uncertain, $"Error running {appDisplayName} command (state may be uncertain): {ex.Message}", Sent: false);
        }
        finally
        {
            ReleaseComObject(view);
            ReleaseComObject(window);
            ReleaseComObject(windows);
            ReleaseComObject(app);
        }
    }

    private static AutomationActionResult WriteExcelCell(string text)
    {
        const string appDisplayName = "Excel";
        var connectResult = TryGetActiveOfficeObject("Excel.Application", appDisplayName, out object? rawApp);
        if (connectResult != null) return connectResult;

        dynamic app = rawApp!;
        dynamic? cell = null;
        try
        {
            cell = app.ActiveCell;
            if (cell == null)
                return new AutomationActionResult(AutomationStatus.Failed, "No active cell.", Sent: false);

            string safeText = ExcelSafeText(text);
            cell.Value2 = safeText;

            object? val = cell.Value2;
            string? readBack = val?.ToString();

            if (readBack != null && (readBack == text || readBack == safeText))
                return new AutomationActionResult(AutomationStatus.Verified, "Written to cell (verified).", Sent: true);

            return new AutomationActionResult(AutomationStatus.Dispatched, "Written to cell.", Sent: true);
        }
        catch (COMException ex) when (IsRetryOrRejected(ex))
        {
            return new AutomationActionResult(AutomationStatus.Failed, $"{appDisplayName} is busy or in cell/text edit mode; command was not sent.", Sent: false);
        }
        catch (Exception ex)
        {
            return new AutomationActionResult(AutomationStatus.Uncertain, $"Error running {appDisplayName} command (state may be uncertain): {ex.Message}", Sent: false);
        }
        finally
        {
            ReleaseComObject(cell);
            ReleaseComObject(app);
        }
    }

    private static AutomationActionResult RunExcelMacro(string name)
    {
        string? nameErr = ValidateMacroName(name);
        if (nameErr != null)
            return new AutomationActionResult(AutomationStatus.Failed, "Invalid macro name.", Sent: false);

        const string appDisplayName = "Excel";
        var connectResult = TryGetActiveOfficeObject("Excel.Application", appDisplayName, out object? rawApp);
        if (connectResult != null) return connectResult;

        dynamic app = rawApp!;
        try
        {
            app.Run(name);
            return new AutomationActionResult(AutomationStatus.Dispatched, "Macro executed.", Sent: true);
        }
        catch (COMException ex) when (IsRetryOrRejected(ex))
        {
            return new AutomationActionResult(AutomationStatus.Failed, $"{appDisplayName} is busy or in cell/text edit mode; command was not sent.", Sent: false);
        }
        catch (Exception ex)
        {
            return new AutomationActionResult(AutomationStatus.Uncertain, $"Error running {appDisplayName} command (state may be uncertain): {ex.Message}", Sent: false);
        }
        finally
        {
            ReleaseComObject(app);
        }
    }

    private static AutomationActionResult InsertWordText(string text)
    {
        const string appDisplayName = "Word";
        var connectResult = TryGetActiveOfficeObject("Word.Application", appDisplayName, out object? rawApp);
        if (connectResult != null) return connectResult;

        dynamic app = rawApp!;
        dynamic? docs = null;
        dynamic? selection = null;
        try
        {
            docs = app.Documents;
            if (docs is null || docs.Count == 0)
                return new AutomationActionResult(AutomationStatus.Failed, "No open document.", Sent: false);

            selection = app.Selection;
            if (selection is null)
                return new AutomationActionResult(AutomationStatus.Failed, "No active Word selection.", Sent: false);
            selection.TypeText(text);
            return new AutomationActionResult(AutomationStatus.Dispatched, "Metin eklendi.", Sent: true);
        }
        catch (COMException ex) when (IsRetryOrRejected(ex))
        {
            return new AutomationActionResult(AutomationStatus.Failed, $"{appDisplayName} is busy or in cell/text edit mode; command was not sent.", Sent: false);
        }
        catch (Exception ex)
        {
            return new AutomationActionResult(AutomationStatus.Uncertain, $"Error running {appDisplayName} command (state may be uncertain): {ex.Message}", Sent: false);
        }
        finally
        {
            ReleaseComObject(selection);
            ReleaseComObject(docs);
            ReleaseComObject(app);
        }
    }

    private static AutomationActionResult SaveActiveDocument(string targetApp)
    {
        string normalized = (targetApp ?? "").Trim().ToLowerInvariant();
        return normalized switch
        {
            "word" => SaveWord(),
            "excel" => SaveExcel(),
            "powerpoint" => SavePowerPoint(),
            _ => new AutomationActionResult(AutomationStatus.Failed, "Invalid application parameter.", Sent: false)
        };
    }

    private static AutomationActionResult SaveWord()
    {
        const string appDisplayName = "Word";
        var connectResult = TryGetActiveOfficeObject("Word.Application", appDisplayName, out object? rawApp);
        if (connectResult != null) return connectResult;

        dynamic app = rawApp!;
        dynamic? docs = null;
        dynamic? doc = null;
        try
        {
            docs = app.Documents;
            if (docs is null || docs.Count == 0)
                return new AutomationActionResult(AutomationStatus.Failed, "No open document.", Sent: false);

            doc = app.ActiveDocument;
            if (doc is null)
                return new AutomationActionResult(AutomationStatus.Failed, "No open document.", Sent: false);

            string path = (string)doc.Path;
            if (string.IsNullOrEmpty(path))
                return new AutomationActionResult(AutomationStatus.Failed, "Document has never been saved; please save it manually first.", Sent: false);

            doc.Save();
            bool saved = (bool)doc.Saved;
            if (saved)
                return new AutomationActionResult(AutomationStatus.Verified, "Kaydedildi (Saved=true).", Sent: true);

            return new AutomationActionResult(AutomationStatus.Dispatched, "Save command sent.", Sent: true);
        }
        catch (COMException ex) when (IsRetryOrRejected(ex))
        {
            return new AutomationActionResult(AutomationStatus.Failed, $"{appDisplayName} is busy or in cell/text edit mode; command was not sent.", Sent: false);
        }
        catch (Exception ex)
        {
            return new AutomationActionResult(AutomationStatus.Uncertain, $"Error running {appDisplayName} command (state may be uncertain): {ex.Message}", Sent: false);
        }
        finally
        {
            ReleaseComObject(doc);
            ReleaseComObject(docs);
            ReleaseComObject(app);
        }
    }

    private static AutomationActionResult SaveExcel()
    {
        const string appDisplayName = "Excel";
        var connectResult = TryGetActiveOfficeObject("Excel.Application", appDisplayName, out object? rawApp);
        if (connectResult != null) return connectResult;

        dynamic app = rawApp!;
        dynamic? workbooks = null;
        dynamic? wb = null;
        try
        {
            workbooks = app.Workbooks;
            if (workbooks is null || workbooks.Count == 0)
                return new AutomationActionResult(AutomationStatus.Failed, "No open workbook.", Sent: false);

            wb = app.ActiveWorkbook;
            if (wb is null)
                return new AutomationActionResult(AutomationStatus.Failed, "No open workbook.", Sent: false);

            string path = (string)wb.Path;
            if (string.IsNullOrEmpty(path))
                return new AutomationActionResult(AutomationStatus.Failed, "Document has never been saved; please save it manually first.", Sent: false);

            wb.Save();
            bool saved = (bool)wb.Saved;
            if (saved)
                return new AutomationActionResult(AutomationStatus.Verified, "Kaydedildi (Saved=true).", Sent: true);

            return new AutomationActionResult(AutomationStatus.Dispatched, "Save command sent.", Sent: true);
        }
        catch (COMException ex) when (IsRetryOrRejected(ex))
        {
            return new AutomationActionResult(AutomationStatus.Failed, $"{appDisplayName} is busy or in cell/text edit mode; command was not sent.", Sent: false);
        }
        catch (Exception ex)
        {
            return new AutomationActionResult(AutomationStatus.Uncertain, $"Error running {appDisplayName} command (state may be uncertain): {ex.Message}", Sent: false);
        }
        finally
        {
            ReleaseComObject(wb);
            ReleaseComObject(workbooks);
            ReleaseComObject(app);
        }
    }

    private static AutomationActionResult SavePowerPoint()
    {
        const string appDisplayName = "PowerPoint";
        var connectResult = TryGetActiveOfficeObject("PowerPoint.Application", appDisplayName, out object? rawApp);
        if (connectResult != null) return connectResult;

        dynamic app = rawApp!;
        dynamic? presentations = null;
        dynamic? pres = null;
        try
        {
            presentations = app.Presentations;
            if (presentations is null || presentations.Count == 0)
                return new AutomationActionResult(AutomationStatus.Failed, "No open presentation.", Sent: false);

            pres = app.ActivePresentation;
            if (pres is null)
                return new AutomationActionResult(AutomationStatus.Failed, "No open presentation.", Sent: false);

            string path = (string)pres.Path;
            if (string.IsNullOrEmpty(path))
                return new AutomationActionResult(AutomationStatus.Failed, "Document has never been saved; please save it manually first.", Sent: false);

            pres.Save();
            object savedVal = pres.Saved;
            bool saved = false;
            if (savedVal is bool b)
            {
                saved = b;
            }
            else if (savedVal is int i)
            {
                saved = (i == -1 || i != 0);
            }
            else if (savedVal != null)
            {
                if (bool.TryParse(savedVal.ToString(), out bool pb))
                    saved = pb;
                else if (int.TryParse(savedVal.ToString(), out int pi))
                    saved = (pi == -1 || pi != 0);
            }

            if (saved)
                return new AutomationActionResult(AutomationStatus.Verified, "Kaydedildi (Saved=true).", Sent: true);

            return new AutomationActionResult(AutomationStatus.Dispatched, "Save command sent.", Sent: true);
        }
        catch (COMException ex) when (IsRetryOrRejected(ex))
        {
            return new AutomationActionResult(AutomationStatus.Failed, $"{appDisplayName} is busy or in cell/text edit mode; command was not sent.", Sent: false);
        }
        catch (Exception ex)
        {
            return new AutomationActionResult(AutomationStatus.Uncertain, $"Error running {appDisplayName} command (state may be uncertain): {ex.Message}", Sent: false);
        }
        finally
        {
            ReleaseComObject(pres);
            ReleaseComObject(presentations);
            ReleaseComObject(app);
        }
    }

    internal static string? ValidateMacroName(string? name)
    {
        if (string.IsNullOrEmpty(name) || !MacroNameRegex.IsMatch(name))
            return "Invalid macro name.";
        return null;
    }

    internal static string ExcelSafeText(string? text)
    {
        if (text == null) return string.Empty;
        if (text.StartsWith('='))
            return "'" + text;
        return text;
    }

    internal static Func<string, bool>? AvailabilityOverride { get; set; }

    internal static bool IsInstalled(string progId)
    {
        return CLSIDFromProgID(progId, out _) >= 0;
    }

    internal static bool IsCommandAvailable(string? commandId)
    {
        if (string.IsNullOrEmpty(commandId) || !commandId.StartsWith("office.", StringComparison.OrdinalIgnoreCase))
            return true;
        if (AvailabilityOverride != null)
            return AvailabilityOverride(commandId);
        if (commandId.StartsWith("office.ppt.", StringComparison.OrdinalIgnoreCase))
            return IsInstalled("PowerPoint.Application");
        if (commandId.StartsWith("office.excel.", StringComparison.OrdinalIgnoreCase))
            return IsInstalled("Excel.Application");
        if (commandId.StartsWith("office.word.", StringComparison.OrdinalIgnoreCase))
            return IsInstalled("Word.Application");
        if (commandId.Equals("office.save", StringComparison.OrdinalIgnoreCase))
            return IsInstalled("Word.Application") || IsInstalled("Excel.Application") || IsInstalled("PowerPoint.Application");
        return true;
    }

    private static string GetArg(SystemCommandCall call, string key)
    {
        return call.Args != null && call.Args.TryGetValue(key, out var v) && v != null ? v : string.Empty;
    }

    private static bool IsRetryOrRejected(COMException ex)
    {
        return ex.HResult == unchecked((int)0x80010001) || ex.HResult == unchecked((int)0x8001010A);
    }

    private static void ReleaseComObject(object? obj)
    {
        if (obj != null && Marshal.IsComObject(obj))
        {
            try
            {
                Marshal.FinalReleaseComObject(obj);
            }
            catch
            {
                // Ignore exceptions raised while releasing COM objects.
            }
        }
    }

    private static AutomationActionResult? TryGetActiveOfficeObject(string progId, string appDisplayName, out object? comObject)
    {
        comObject = null;
        int clsidHr = CLSIDFromProgID(progId, out Guid clsid);
        if (clsidHr < 0)
        {
            return new AutomationActionResult(AutomationStatus.Failed, $"{appDisplayName} is not installed on this computer.", Sent: false);
        }

        int hr = GetActiveObject(ref clsid, IntPtr.Zero, out object ppunk);
        if (hr == unchecked((int)0x800401E3)) // MK_E_UNAVAILABLE
        {
            return new AutomationActionResult(AutomationStatus.Failed, $"{appDisplayName} is not open (or is running as Administrator and not visible).", Sent: false);
        }
        if (hr != 0)
        {
            return new AutomationActionResult(AutomationStatus.Failed, $"Could not connect to {appDisplayName} instance (HRESULT: 0x{hr:X8}).", Sent: false);
        }

        comObject = ppunk;
        return null;
    }

    [ComImport]
    [Guid("00000016-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMessageFilter
    {
        [PreserveSig]
        int HandleInComingCall(int dwCallType, IntPtr hTaskCaller, int dwTickCount, IntPtr lpInterfaceInfo);

        [PreserveSig]
        int RetryRejectedCall(IntPtr hTaskCallee, int dwTickCount, int dwRejectType);

        [PreserveSig]
        int MessagePending(IntPtr hTaskCallee, int dwTickCount, int dwPendingType);
    }

    [ComVisible(true)]
    private sealed class RetryFilter : IMessageFilter
    {
        public int HandleInComingCall(int dwCallType, IntPtr hTaskCaller, int dwTickCount, IntPtr lpInterfaceInfo)
        {
            return 0; // SERVERCALL_ISHANDLED
        }

        public int RetryRejectedCall(IntPtr hTaskCallee, int dwTickCount, int dwRejectType)
        {
            // SERVERCALL_RETRYLATER: retry in 200 ms within 3 s, otherwise cancel.
            if (dwRejectType == 2 && dwTickCount < 3000)
            {
                return 200;
            }
            return -1;
        }

        public int MessagePending(IntPtr hTaskCallee, int dwTickCount, int dwPendingType)
        {
            return 2; // PENDINGMSG_WAITDEFPROCESS
        }
    }

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoRegisterMessageFilter(IMessageFilter? lpMessageFilter, out IMessageFilter? lpmmFilter);

    [DllImport("ole32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int CLSIDFromProgID([MarshalAs(UnmanagedType.LPWStr)] string lpszProgID, out Guid lpclsid);

    [DllImport("oleaut32.dll", PreserveSig = true)]
    private static extern int GetActiveObject(ref Guid rclsid, IntPtr pvReserved, [MarshalAs(UnmanagedType.IUnknown)] out object ppunk);
}
