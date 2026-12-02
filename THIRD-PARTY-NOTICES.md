# Third-party notices

ShutterSpool's [MIT License](LICENSE) covers its original code, documentation and project-created artwork.
Third-party material retains its own license; the project license does not replace those terms.
The source repository's package manifests and lockfiles identify dependencies fetched during a build.
Redistributing a built application or container requires preserving the notices and source obligations for the components actually included.

## Application dependencies

The Server image includes the notices for its bundled NuGet packages in `/app/licenses/dotnet/`
and notices for dependencies compiled into the web output at `/app/wwwroot/WEB-DEPENDENCY-NOTICES.md`.
The Compose ZIP carries the notices for its own assets, including the sign-in theme font below.

## Manrope font

Copyright 2018 The Manrope Project Authors.
The unmodified Manrope font is distributed under the SIL Open Font License 1.1.
The complete copyright and license accompany the [web font](https://github.com/SeWieland/ShutterSpool/blob/main/src/ShutterSpool.Web/public/Manrope-OFL.txt),
[sign-in theme font](https://github.com/SeWieland/ShutterSpool/blob/main/src/ShutterSpool.AppHost/Themes/shutterspool/login/resources/fonts/Manrope-OFL.txt)
and [Android font](https://github.com/SeWieland/ShutterSpool/blob/main/src/ShutterSpool.Mobile/assets/Manrope-OFL.txt).
The Server image includes `/app/wwwroot/Manrope-OFL.txt`, and the Compose ZIP includes `package/theme/login/resources/fonts/Manrope-OFL.txt`. Android source builds bundle their own license copy.
See the [asset guide](https://github.com/SeWieland/ShutterSpool/blob/main/assets/workspace/README.md) for provenance.

## Lucide icons

The web application bundles Lucide icons from its pinned `@iconify-json/lucide` dependency.
Lucide artwork is distributed under the ISC License, copyright 2026 Lucide Icons and Contributors.
Icons derived from Feather retain the MIT License, copyright 2013-present Cole Bemis.
The complete copyright notices, licenses and derived-icon list accompany the [web icons](https://github.com/SeWieland/ShutterSpool/blob/main/src/ShutterSpool.Web/public/lucide-LICENSE.txt), based on the [upstream Lucide license](https://github.com/lucide-icons/lucide/blob/main/LICENSE).
The Server image includes these terms at `/app/wwwroot/lucide-LICENSE.txt`; **Profile → About & licenses** also links to them.

## SFTPGo camera ingress

ShutterSpool uses the separate, unmodified SFTPGo Community container for camera FTP/FTPS ingress.
SFTPGo is developed by Nicola Murino and contributors. ShutterSpool is not endorsed by or affiliated with them.
The [canonical image pin](https://github.com/SeWieland/ShutterSpool/blob/main/deploy/images/compose.yaml) selects the container.

<!-- BEGIN GENERATED SFTPGo ATTRIBUTION -->
Builds replace this paragraph with the selected image's version and matching source, LICENSE and NOTICE links.
Run `node tools/generate-attribution.mjs` from the source root to inspect `artifacts/attribution/sftpgo.json` and the generated notices.
<!-- END GENERATED SFTPGo ATTRIBUTION -->

For upstream's current development sources and terms, see the [SFTPGo repository](https://github.com/drakkan/sftpgo),
[AGPL license](https://github.com/drakkan/sftpgo/blob/main/LICENSE), [additional terms](https://github.com/drakkan/sftpgo/blob/main/NOTICE)
and [licensing/trademark policy](https://sftpgo.com/licensing). Released artifacts provide revision-specific links in the section above and in the app's **About & licenses** dialog.

The repository configures this image; it does not vendor SFTPGo or its proprietary WebAdmin/WebClient theme.
The configured HTTP administration interface is disabled. See the [camera-edge guide](https://github.com/SeWieland/ShutterSpool/blob/main/src/ShutterSpool.AppHost/README.md#camera-ingress) for integration details.
Use, distribution and hosting must satisfy SFTPGo's applicable license, notice and trademark terms, including attribution and access to matching source.
The MIT grant for ShutterSpool does not establish that the integrated deployment is an independent aggregate, waive any applicable AGPL obligations, or grant commercial rights to SFTPGo's trademarks.
Review those conditions before distributing the integrated product or offering it as a paid service; this source repository is not a compliance certification for either use.
