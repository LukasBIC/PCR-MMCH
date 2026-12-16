# Licence použitých knihoven a SBOM

Verze **0.11.1 / 0.11.2** (kód aplikace shodný), stav k 16. 12. 2026. Strojově čitelné SBOM jsou v předávacím balíku
(`sbom/sbom-image.cdx.json` – CycloneDX, `sbom/sbom-image.spdx.json` – SPDX, vytvořeno nástrojem Syft z image
`pcr-mmch:git-d641c85b723f`), licence NuGet balíků byly přečteny z jejich `.nuspec`.

## Závěr

- **Žádná součást aplikace ani image není pod licencí AGPL.** Knihovny aplikace jsou pod MIT, Apache-2.0
  a PostgreSQL License. PDFsharp/MigraDoc (AGPL od 6.5) ani iText se záměrně nepoužívají.
- Systémové balíčky základního image Ubuntu 24.04 (dodává Microsoft v `mcr.microsoft.com/dotnet/aspnet`) jsou
  pod obvyklými licencemi distribuce (GPL/LGPL/MIT/BSD …). Používají se jako běhové prostředí bez úprav; při předání
  image třetí straně platí povinnosti těchto licencí (zdrojové kódy jsou dostupné z archivu Ubuntu).
- Nástroje použité jen při vývoji a testech (nejsou v image aplikace): Playwright a Chromium (Apache-2.0 / BSD),
  pdf-lib (MIT), marked (MIT), xUnit (Apache-2.0), coverlet (MIT), ReportGenerator (Apache-2.0), Docnet.Core
  s PDFium (MIT / BSD), ZXing.Net (Apache-2.0), Poppler `pdfsig` (GPL, jen v dočasném kontejneru), Mailpit (MIT),
  Trivy (Apache-2.0), Syft (Apache-2.0).
- Písmo DejaVu Sans vložené do PDF protokolů: licence Bitstream Vera / public domain
  (`src/PcrMmch.Web/Resources/Fonts/LICENSE-DejaVu.txt`).
- Kód aplikace: repozitář nemá vlastní licenční soubor (soukromý repozitář); licenční podmínky kódu určí zadavatel.

## Knihovny projektu aplikace (NuGet)

Přímé i tranzitivní závislosti `PcrMmch.Web`, včetně balíčků potřebných jen při sestavení (EF Core Design, Roslyn, Mono.TextTemplating – v image nejsou). Do image se dostávají jen běhové knihovny: MailKit, MimeKit, EF Core, Npgsql, PdfPig, Net.Codecrete.QrCodeGenerator a sdílený framework ASP.NET Core / .NET (viz SBOM).

| Balíček | Verze | Licence |
|---|---|---|
| Humanizer.Core | 2.14.1 | MIT |
| MailKit | 5.1.0 | MIT |
| Microsoft.AspNetCore.Identity.EntityFrameworkCore | 10.0.16 | MIT |
| Microsoft.Build.Framework | 18.0.2 | MIT |
| Microsoft.CodeAnalysis.Analyzers | 3.11.0 | MIT |
| Microsoft.CodeAnalysis.Common | 5.0.0 | MIT |
| Microsoft.CodeAnalysis.CSharp | 5.0.0 | MIT |
| Microsoft.CodeAnalysis.CSharp.Workspaces | 5.0.0 | MIT |
| Microsoft.CodeAnalysis.Workspaces.Common | 5.0.0 | MIT |
| Microsoft.CodeAnalysis.Workspaces.MSBuild | 5.0.0 | MIT |
| Microsoft.EntityFrameworkCore | 10.0.16 | MIT |
| Microsoft.EntityFrameworkCore.Abstractions | 10.0.16 | MIT |
| Microsoft.EntityFrameworkCore.Analyzers | 10.0.16 | MIT |
| Microsoft.EntityFrameworkCore.Design | 10.0.16 | MIT |
| Microsoft.EntityFrameworkCore.Relational | 10.0.16 | MIT |
| Microsoft.Extensions.DependencyModel | 10.0.16 | MIT |
| Microsoft.Extensions.Diagnostics.HealthChecks.EntityFrameworkCore | 10.0.16 | MIT |
| Microsoft.VisualStudio.SolutionPersistence | 1.0.52 | MIT |
| MimeKit.Core | 5.1.0 | MIT |
| Mono.TextTemplating | 3.0.0 | MIT |
| Net.Codecrete.QrCodeGenerator | 3.2.1 | MIT |
| Newtonsoft.Json | 13.0.4 | MIT |
| Npgsql | 10.0.4 | PostgreSQL |
| Npgsql.EntityFrameworkCore.PostgreSQL | 10.0.4 | PostgreSQL |
| PdfPig | 0.1.16 | Apache-2.0 |
| System.CodeDom | 6.0.0 | MIT |
| System.Composition | 9.0.0 | MIT |
| System.Composition.AttributedModel | 9.0.0 | MIT |
| System.Composition.Convention | 9.0.0 | MIT |
| System.Composition.Hosting | 9.0.0 | MIT |
| System.Composition.Runtime | 9.0.0 | MIT |
| System.Composition.TypedParts | 9.0.0 | MIT |
| System.Security.Cryptography.Pkcs | 10.0.16 | MIT |

## Knihovny jen pro testy (NuGet, nejsou v image)

Celkem 54 balíčků: MIT 45×, Apache-2.0 8×, Apache-2.0 (licenseUrl xunit) 1×. Přímé závislosti:

| Balíček | Verze | Licence |
|---|---|---|
| coverlet.collector | 6.0.4 | MIT |
| Docnet.Core | 2.6.0 | MIT |
| Microsoft.AspNetCore.Mvc.Testing | 10.0.16 | MIT |
| Microsoft.NET.Test.Sdk | 17.14.1 | MIT |
| xunit | 2.9.3 | Apache-2.0 |
| xunit.runner.visualstudio | 3.1.4 | Apache-2.0 |
| ZXing.Net | 0.16.11 | Apache-2.0 |

## Systémové balíčky image (Ubuntu 24.04, deb)

Celkem 97 balíčků. ¹ = licence doplněna ručně podle copyright souboru Debianu/Ubuntu (Syft ji nenačetl).

| Balíček | Verze | Licence (SPDX) |
|---|---|---|
| apt | 2.8.4ubuntu0.1 | BSD-3-Clause AND LicenseRef-Expat AND GPL-2.0-only AND GPL-2.0-or-later |
| base-files | 13ubuntu10.5 | GPL-2.0-or-later ¹ |
| base-passwd | 3.6.3build1 | GPL-2.0-only AND LicenseRef-public-domain |
| bash | 5.2.21-2ubuntu4 | BSD-4-Clause-UC AND GFDL-1.3-only AND LicenseRef-GFDL-NIV-1.3 AND GPL-2.0-only AND GPL-2.0-or-later AND GPL-3.… |
| bsdutils | 1:2.39.3-9ubuntu6.6 | BSD-3-Clause AND BSD-4-Clause AND LicenseRef-BSLA AND GPL-2.0-only AND GPL-2.0-or-later AND GPL-3.0-only AND G… |
| ca-certificates | 20261130ubuntu0.24.04.1 | GPL-2.0-only AND GPL-2.0-or-later AND MPL-2.0 |
| coreutils | 9.4-3ubuntu6.3 | BSD-4-Clause-UC AND FSFULLR AND GFDL-1.3-only AND LicenseRef-GFDL-NIV-1.3 AND GPL-3.0-only AND GPL-3.0-or-late… |
| dash | 0.5.12-6ubuntu5 | BSD-3-Clause AND BSD-3-Clause AND GPL-2.0-only AND GPL-2.0-or-later AND LicenseRef-public-domain |
| debconf | 1.5.86ubuntu1 | BSD-2-Clause |
| debianutils | 5.17build1 | GPL-2.0-only AND GPL-2.0-or-later AND SMAIL-GPL AND LicenseRef-public-domain |
| diffutils | 1:3.10-1ubuntu0.1 | FSFAP AND FSFULLR AND GFDL-1.3-only AND LicenseRef-GFDL-NIV-1.3 AND GPL-2.0-only AND GPL-2.0-or-later AND GPL-… |
| dpkg | 1.22.6ubuntu6.6 | GPL-2.0-only AND GPL-2.0-or-later AND LicenseRef-public-domain-s-s-d |
| e2fsprogs | 1.47.0-2.4~exp1ubuntu4.1 | Apache-2.0 AND Apache-2.0 AND BSD-3-Clause AND LicenseRef-GPL AND GPL-2.0-only AND GPL-2.0-or-later AND ISC AN… |
| findutils | 4.9.0-5build1 | BSD-3-Clause AND FSFAP AND FSFULLR AND GFDL-1.3-only AND LicenseRef-GFDL-NIV-1.3- AND LicenseRef-GPL AND GPL-2… |
| gcc-14-base | 14.2.0-4ubuntu2~24.04.1 | GPL-3.0-or-later WITH GCC-exception-3.1 ¹ |
| gpgv | 2.4.4-2ubuntu17.6 | BSD-3-Clause AND CC0-1.0 AND LicenseRef-Expat AND GPL-2.0-or-later AND GPL-2.0-only AND GPL-3.0-only AND GPL-3… |
| grep | 3.11-4build1 | GPL-3.0-only AND GPL-3.0-or-later |
| gzip | 1.12-1ubuntu3.2 | LicenseRef-FSF-manpages AND LicenseRef-GFDL-1.3--no-invariant AND LicenseRef-GFDL-3 AND GPL-3.0-only AND GPL-3… |
| hostname | 3.23+nmu2ubuntu2 | GPL-2.0-only |
| init-system-helpers | 1.66ubuntu1 | BSD-3-Clause AND GPL-2.0-only AND GPL-2.0-or-later |
| libacl1 | 2.3.2-1build1.1 | GPL-2.0-only AND GPL-2.0-or-later AND LGPL-2.0-or-later AND LGPL-2.1-only |
| libapt-pkg6.0t64 | 2.8.4ubuntu0.1 | BSD-3-Clause AND LicenseRef-Expat AND GPL-2.0-only AND GPL-2.0-or-later |
| libassuan0 | 2.5.6-1build1 | LicenseRef-GAP AND LicenseRef-GAP-FSF AND GPL-2.0-only AND GPL-2.0-or-later AND GPL-3.0-only AND GPL-3.0-or-la… |
| libattr1 | 1:2.5.2-1ubuntu0.1 | GPL-2.0-only AND GPL-2.0-or-later AND LGPL-2.0-or-later AND LGPL-2.1-only |
| libaudit-common | 1:3.1.2-2.1ubuntu0.1 | GPL-1.0-only AND GPL-2.0-only AND LGPL-2.1-only |
| libaudit1 | 1:3.1.2-2.1ubuntu0.1 | GPL-1.0-only AND GPL-2.0-only AND LGPL-2.1-only |
| libblkid1 | 2.39.3-9ubuntu6.6 | BSD-3-Clause AND BSD-4-Clause AND LicenseRef-BSLA AND GPL-2.0-only AND GPL-2.0-or-later AND GPL-3.0-only AND G… |
| libbz2-1.0 | 1.0.8-5.1ubuntu0.1 | LicenseRef-BSD-variant AND GPL-2.0-only |
| libc-bin | 2.39-0ubuntu8.12 | LGPL-2.1-or-later ¹ |
| libc6 | 2.39-0ubuntu8.12 | LGPL-2.1-or-later ¹ |
| libcap-ng0 | 0.8.4-2build2 | GPL-2.0-only AND GPL-2.0-or-later AND GPL-3.0-only AND LGPL-2.1-only AND LGPL-2.1-or-later |
| libcap2 | 1:2.66-5ubuntu2.4 | BSD-3-Clause AND GPL-2.0-only AND GPL-2.0-or-later |
| libcom-err2 | 1.47.0-2.4~exp1ubuntu4.1 | Apache-2.0 AND Apache-2.0 AND BSD-3-Clause AND LicenseRef-GPL AND GPL-2.0-only AND GPL-2.0-or-later AND ISC AN… |
| libcrypt1 | 1:4.4.36-4build1 | LGPL-2.1-or-later ¹ |
| libdb5.3t64 | 5.3.28+dfsg2-7 | LicenseRef-Artistic AND BSD-3-Clause AND LicenseRef-BSD-3-clause-fjord AND LicenseRef-GPL AND GPL-3.0-only AND… |
| libdebconfclient0 | 0.271ubuntu3 | BSD-2-Clause AND BSD-2-Clause AND GPL-2.0-only AND GPL-2.0-or-later |
| libext2fs2t64 | 1.47.0-2.4~exp1ubuntu4.1 | Apache-2.0 AND Apache-2.0 AND BSD-3-Clause AND LicenseRef-GPL AND GPL-2.0-only AND GPL-2.0-or-later AND ISC AN… |
| libffi8 | 3.4.6-1build1 | LicenseRef-Expat AND LicenseRef-GPL AND GPL-2.0-or-later AND GPL-3.0-or-later AND MPL-1.1 AND X11 AND LicenseR… |
| libgcc-s1 | 14.2.0-4ubuntu2~24.04.1 | GPL-3.0-or-later WITH GCC-exception-3.1 ¹ |
| libgcrypt20 | 1.10.3-2ubuntu0.2 | LGPL-2.1-or-later ¹ |
| libgmp10 | 2:6.3.0+dfsg-2ubuntu6.1 | GPL-2.0-only AND GPL-2.0-or-later AND GPL-3.0-only AND GPL-3.0-or-later AND LGPL-3.0-only AND LGPL-3.0-or-late… |
| libgnutls30t64 | 3.8.3-1.1ubuntu3.6 | LGPL-2.1-or-later ¹ |
| libgpg-error0 | 1.47-3build2.1 | BSD-3-Clause AND GPL-3.0-only AND GPL-3.0-or-later AND LGPL-2.1-only AND LGPL-2.1-or-later AND LicenseRef-g10-… |
| libhogweed6t64 | 3.9.1-2.2build1.1 | LicenseRef-Expat AND LicenseRef-GAP AND LicenseRef-GPL AND GPL-2.0-only AND GPL-2.0-or-later AND GPL-3.0-or-la… |
| libicu74 | 74.2-1ubuntu3.3 | GPL-3.0-only AND MIT |
| libidn2-0 | 2.3.7-2build1.1 | GPL-2.0-only AND GPL-2.0-or-later AND GPL-3.0-only AND GPL-3.0-or-later AND LGPL-3.0-only AND LGPL-3.0-or-late… |
| liblz4-1 | 1.9.4-1build1.1 | BSD-2-Clause AND GPL-2.0-only AND GPL-2.0-or-later |
| liblzma5 | 5.6.1+really5.4.5-1ubuntu0.4 | LicenseRef-Autoconf AND GPL-2.0-only AND GPL-2.0-or-later AND GPL-3.0-only AND LGPL-2.0-only AND LGPL-2.1-only… |
| libmd0 | 1.1.0-2build1.1 | BSD-2-Clause AND BSD-2-Clause AND BSD-3-Clause AND LicenseRef-BSD-3-clause-Aaron-D-Gifford AND Beerware AND IS… |
| libmount1 | 2.39.3-9ubuntu6.6 | BSD-3-Clause AND BSD-4-Clause AND LicenseRef-BSLA AND GPL-2.0-only AND GPL-2.0-or-later AND GPL-3.0-only AND G… |
| libncursesw6 | 6.4+20240113-1ubuntu2.2 | BSD-3-Clause AND LicenseRef-MIT-X11 AND X11 |
| libnettle8t64 | 3.9.1-2.2build1.1 | LicenseRef-Expat AND LicenseRef-GAP AND LicenseRef-GPL AND GPL-2.0-only AND GPL-2.0-or-later AND GPL-3.0-or-la… |
| libnpth0t64 | 1.6-3.1build1 | LGPL-2.1-only AND LGPL-2.1-or-later |
| libp11-kit0 | 0.25.3-4ubuntu2.2 | Apache-2.0 AND BSD-3-Clause AND FSFAP AND FSFULLR AND GPL-2.0-or-later AND GPL-3.0-or-later AND ISC AND LGPL-2… |
| libpam-modules | 1.5.3-5ubuntu5.7 | BSD-3-Clause AND LicenseRef-BSD-tcp-wrappers AND Beerware AND LicenseRef-GPL AND GPL-2.0-only AND GPL-2.0-or-l… |
| libpam-modules-bin | 1.5.3-5ubuntu5.7 | BSD-3-Clause AND LicenseRef-BSD-tcp-wrappers AND Beerware AND LicenseRef-GPL AND GPL-2.0-only AND GPL-2.0-or-l… |
| libpam-runtime | 1.5.3-5ubuntu5.7 | BSD-3-Clause AND LicenseRef-BSD-tcp-wrappers AND Beerware AND LicenseRef-GPL AND GPL-2.0-only AND GPL-2.0-or-l… |
| libpam0g | 1.5.3-5ubuntu5.7 | BSD-3-Clause AND LicenseRef-BSD-tcp-wrappers AND Beerware AND LicenseRef-GPL AND GPL-2.0-only AND GPL-2.0-or-l… |
| libpcre2-8-0 | 10.42-4ubuntu2.2 | BSD-2-Clause AND BSD-3-Clause AND LicenseRef-BSD-3-clause-Cambridge AND X11 AND LicenseRef-public-domain |
| libproc2-0 | 2:4.0.4-4ubuntu3.3 | GPL-2.0-only AND GPL-2.0-or-later AND LGPL-2.0-only AND LGPL-2.0-or-later AND LGPL-2.1-only AND LGPL-2.1-or-la… |
| libseccomp2 | 2.5.5-1ubuntu3.1 | LGPL-2.1-only |
| libselinux1 | 3.5-2ubuntu2.1 | GPL-2.0-only AND LicenseRef-public-domain |
| libsemanage-common | 3.5-1build5 | GPL-2.0-only AND LGPL-2.1-only AND LGPL-2.1-or-later |
| libsemanage2 | 3.5-1build5 | GPL-2.0-only AND LGPL-2.1-only AND LGPL-2.1-or-later |
| libsepol2 | 3.5-2build1 | GPL-2.0-only AND GPL-2.0-or-later AND LGPL-2.1-only AND LGPL-2.1-or-later AND Zlib |
| libsmartcols1 | 2.39.3-9ubuntu6.6 | BSD-3-Clause AND BSD-4-Clause AND LicenseRef-BSLA AND GPL-2.0-only AND GPL-2.0-or-later AND GPL-3.0-only AND G… |
| libss2 | 1.47.0-2.4~exp1ubuntu4.1 | Apache-2.0 AND Apache-2.0 AND BSD-3-Clause AND LicenseRef-GPL AND GPL-2.0-only AND GPL-2.0-or-later AND ISC AN… |
| libssl3t64 | 3.0.13-0ubuntu3.18 | Apache-2.0 AND LicenseRef-Artistic AND GPL-1.0-only AND GPL-1.0-or-later |
| libstdc++6 | 14.2.0-4ubuntu2~24.04.1 | GPL-3.0-or-later WITH GCC-exception-3.1 ¹ |
| libsystemd0 | 255.4-1ubuntu8.19 | CC0-1.0 AND LicenseRef-Expat AND GPL-2.0-only AND GPL-2.0-or-later AND LGPL-2.1-only AND LGPL-2.1-or-later AND… |
| libtasn1-6 | 4.19.0-3ubuntu0.24.04.2 | LGPL-2.1-or-later ¹ |
| libtinfo6 | 6.4+20240113-1ubuntu2.2 | BSD-3-Clause AND LicenseRef-MIT-X11 AND X11 |
| libudev1 | 255.4-1ubuntu8.19 | CC0-1.0 AND LicenseRef-Expat AND GPL-2.0-only AND GPL-2.0-or-later AND LGPL-2.1-only AND LGPL-2.1-or-later AND… |
| libunistring5 | 1.1-2build1.1 | LicenseRef-FreeSoftware AND GFDL-1.2-only AND LicenseRef-GFDL-NIV-1.2- AND GPL-2.0-only AND GPL-2.0-or-later A… |
| libuuid1 | 2.39.3-9ubuntu6.6 | BSD-3-Clause AND BSD-4-Clause AND LicenseRef-BSLA AND GPL-2.0-only AND GPL-2.0-or-later AND GPL-3.0-only AND G… |
| libxxhash0 | 0.8.2-2build1 | BSD-2-Clause AND GPL-2.0-only AND GPL-2.0-or-later |
| libzstd1 | 1.5.5+dfsg2-2build1.1 | BSD-3-Clause AND LicenseRef-Expat AND GPL-2.0-only AND Zlib |
| login | 1:4.13+dfsg1-4ubuntu3.2 | BSD-3-Clause AND GPL-1.0-only AND GPL-2.0-only AND GPL-2.0-or-later AND LicenseRef-public-domain |
| logsave | 1.47.0-2.4~exp1ubuntu4.1 | Apache-2.0 AND Apache-2.0 AND BSD-3-Clause AND LicenseRef-GPL AND GPL-2.0-only AND GPL-2.0-or-later AND ISC AN… |
| mawk | 1.3.4.20240123-1build1 | CC-BY-3.0 AND GPL-2.0-only AND GPL-2.0-only AND X11 |
| mount | 2.39.3-9ubuntu6.6 | BSD-3-Clause AND BSD-4-Clause AND LicenseRef-BSLA AND GPL-2.0-only AND GPL-2.0-or-later AND GPL-3.0-only AND G… |
| ncurses-base | 6.4+20240113-1ubuntu2.2 | BSD-3-Clause AND LicenseRef-MIT-X11 AND X11 |
| ncurses-bin | 6.4+20240113-1ubuntu2.2 | BSD-3-Clause AND LicenseRef-MIT-X11 AND X11 |
| openssl | 3.0.13-0ubuntu3.18 | Apache-2.0 AND LicenseRef-Artistic AND GPL-1.0-only AND GPL-1.0-or-later |
| passwd | 1:4.13+dfsg1-4ubuntu3.2 | BSD-3-Clause AND GPL-1.0-only AND GPL-2.0-only AND GPL-2.0-or-later AND LicenseRef-public-domain |
| perl-base | 5.38.2-3.2ubuntu0.7 | LicenseRef-Artistic AND Artistic-2.0 AND Artistic-dist AND BSD-3-Clause AND LicenseRef-BSD-3-clause-GENERIC AN… |
| procps | 2:4.0.4-4ubuntu3.3 | GPL-2.0-only AND GPL-2.0-or-later AND LGPL-2.0-only AND LGPL-2.0-or-later AND LGPL-2.1-only AND LGPL-2.1-or-la… |
| sed | 4.9-2ubuntu0.24.04.1 | BSD-4-Clause-UC AND BSL-1.0 AND GFDL-1.3-only AND LicenseRef-GFDL-NIV-1.3- AND GPL-3.0-only AND GPL-3.0-or-lat… |
| sensible-utils | 0.0.22 | LicenseRef-All-permissive AND BSD-2-Clause AND GPL-2.0-only AND GPL-2.0-or-later AND LicenseRef-configure AND … |
| sysvinit-utils | 3.08-6ubuntu3 | GPL-2.0-only AND GPL-2.0-only AND GPL-2.0-or-later AND GPL-3.0-only AND GPL-3.0-only AND LGPL-2.1-only AND LGP… |
| tar | 1.35+dfsg-3ubuntu0.4 | GPL-2.0-only AND GPL-2.0-or-later AND GPL-3.0-only AND GPL-3.0-or-later AND LGPL-2.1-only AND LGPL-2.1-or-late… |
| tzdata | 2026f-0ubuntu0.24.04.1 | ICU AND LicenseRef-public-domain |
| tzdata-legacy | 2026f-0ubuntu0.24.04.1 | ICU AND LicenseRef-public-domain |
| ubuntu-keyring | 2023.11.28.1 | GPL-2.0-or-later ¹ |
| unminimize | 0.2.1 | GPL-2.0-only AND GPL-2.0-or-later |
| util-linux | 2.39.3-9ubuntu6.6 | BSD-3-Clause AND BSD-4-Clause AND LicenseRef-BSLA AND GPL-2.0-only AND GPL-2.0-or-later AND GPL-3.0-only AND G… |
| zlib1g | 1:1.3.dfsg-3.1ubuntu2.3 | Zlib |

Kontrola AGPL (NuGet i image): **0 nálezů**.
