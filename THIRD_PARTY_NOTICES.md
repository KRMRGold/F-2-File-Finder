# Third-party notices

These terms are separate from F-2's own code. This is a dependency and installer review, not release approval.

| Component | Verified release / license source |
| --- | --- |
| Markdig 1.6.0 | [NuGet](https://www.nuget.org/packages/Markdig/1.6.0); BSD-2-Clause; [exact source license](https://github.com/xoofx/markdig/blob/8b4ffd59be3c5d7e80b5c097ec384e7c583ceb0f/license.txt) |
| Microsoft.WindowsAppSDK 2.7.0 | [NuGet](https://www.nuget.org/packages/Microsoft.WindowsAppSDK/2.7.0); [Microsoft Software License Terms](https://www.nuget.org/packages/Microsoft.WindowsAppSDK/2.7.0/License) in the package (not simply the WinUI source MIT license) |
| Microsoft.Windows.SDK.BuildTools 10.0.26100.4654 | [NuGet](https://www.nuget.org/packages/Microsoft.Windows.SDK.BuildTools/10.0.26100.4654); [Microsoft SDK terms](https://aka.ms/WinSDKLicenseURL) |
| NSIS installer | [NSIS terms](https://nsis.sourceforge.io/License); zlib/libpng and component-specific terms, including CPL 1.0 for the LZMA module used by packaging/F2.nsi. Exact installed NSIS version and emitted installer components are not yet verified. |

## Distribution review required

F-2's original source is GPL-3.0-or-later. Before public binary distribution, verify whether the exact Microsoft runtime components qualify for the GPL system-library exception or can otherwise be combined and distributed compatibly. Review any required end-user terms against GPL sections 7, 10 and 12; do not impose additional restrictions on recipients' GPL rights. If obligations cannot be reconciled, do not distribute that combined artifact. Provide the GPL license, required notices and corresponding source in accordance with GPL section 6 for any covered binary distribution. This compatibility review is unresolved.

F-2 sets WindowsAppSDKSelfContained=true. The exact Windows App SDK 2.7.0 package terms, section 3, permit the app-bundled designated files for both deployment modes, with conditions: substantial application functionality, protective terms accepted by distributors and external users, specified indemnification, notice retention, and restrictions on trademarks and redistribution of Microsoft's source. Check section 3 in the exact package, the actual payload and all Windows App SDK subpackage terms; do not substitute an MIT notice for these conditions. Confirm any appropriate installer/end-user terms before distributing a new setup. Existing releases have not been inspected. The SDK build tools are not automatically authorized for redistribution just because they can be used to build an app. Preserve applicable Microsoft and NSIS notices and review the emitted installer, including compression module obligations.

Markdig's full notice below must accompany applicable redistributions. The packaging candidate copies this consolidated file into `app/ThirdPartyNotices/THIRD_PARTY_NOTICES.md` alongside the license files collected from restored packages. The copy path and generated installer manifest require Windows verification.

The public-distribution packaging mode requires an explicitly supplied, legally reviewed end-user terms text file; it adds an interactive acceptance page, rejects silent installation, and includes the same terms in the installed application. The project's own copyright/license is not changed. No terms have been drafted or approved as part of this change. An acceptance screen alone is not proof of sufficient Microsoft protection or license compliance. Follow the [release checklist](docs/DEVELOPMENT.md#distribution-candidate-public-setup) before publishing; distribution remains conditional on verified artifact contents and applicable terms.

## Markdig 1.6.0 — upstream notice

````text
Copyright (c) 2016-2026, Alexandre Mutel
All rights reserved.

Redistribution and use in source and binary forms, with or without modification
, are permitted provided that the following conditions are met:

1. Redistributions of source code must retain the above copyright notice, this 
   list of conditions and the following disclaimer.

2. Redistributions in binary form must reproduce the above copyright notice, 
   this list of conditions and the following disclaimer in the documentation 
   and/or other materials provided with the distribution.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND 
ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED 
WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE 
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL 
DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR 
SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER 
CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE 
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
````
