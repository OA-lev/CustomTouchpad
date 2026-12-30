# GPLv3 Section 7 Additional Permission — WebView2 & Platform Linking Exception

Copyright (C) 2026 OA-lev (CustomTouchpad)

As a special exception to the terms and conditions of the GNU General Public License version 3 (GPL-3.0), under **Section 7 (Additional Terms)** of that license, the copyright holders of **CustomTouchpad** grant you additional permission to link, combine, and convey this Program together with the following components ("Excluded Platform Components"):

1. **Microsoft Edge WebView2 SDK & Loader binaries** (`Microsoft.Web.WebView2.Core.dll`, `Microsoft.Web.WebView2.WinForms.dll`, `Microsoft.Web.WebView2.Wpf.dll`, `WebView2Loader.dll`), and the Microsoft Edge WebView2 Runtime.
2. **Standard Microsoft Windows operating system and .NET / WinRT platform libraries and runtimes** distributed as part of Windows or the official .NET self-contained runtime (`System.*`, `Microsoft.*`, `WinRT.Runtime.dll`, `Microsoft.Windows.SDK.NET.dll`, and native Windows APIs).

This additional permission covers:

- Compiling, linking (statically or dynamically), and executing CustomTouchpad with the Excluded Platform Components; and
- Conveying resulting object code or packaged binaries (such as the portable zip release) that include or depend on the Excluded Platform Components, **without** obligating you to provide source code for those Excluded Platform Components under GPL-3.0, provided that:
  - You comply with the GPL-3.0 for CustomTouchpad itself (and all other GPL-covered parts of the work);
  - You preserve all applicable copyright notices and license terms for the Excluded Platform Components (see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)); and
  - You do not claim that this exception grants rights to modify or redistribute the Excluded Platform Components beyond what their own licenses permit.

If you modify CustomTouchpad, you may extend this exception to your version of the Program, but you are not obligated to do so. If you do not wish to do so, delete this exception statement from your modified version.

## Contributions

By submitting a pull request or other contribution intended for inclusion in CustomTouchpad, you agree to license your contribution under the GNU General Public License v3.0 **together with** this Section 7 Additional Permission, unless you explicitly state otherwise in writing.
