# Working on WWCP_Core

WWCP_Core holds the entities of e-mobility - charging pools, stations, EVSEs,
operators, roaming networks - and the messages, signatures and networking
nodes of the World Wide Charging Protocol, in C# on .NET 11. Many repositories
build on it. Use English for code, comments, documentation and commit
messages.

## Find the right project

| Area | Where |
| --- | --- |
| Identifications, signatures, charging tickets, WebSockets and the networking node | `WWCP_CoreData/` |
| Entities, commands and data structures of roaming networks | `WWCP_Core/` |
| Messages and routing between networking nodes | `WWCP_OverlayNetworking/`, `WWCP_OverlayNetworking2/` |
| The HTTP API | `WWCP_HTTPAPI/` |
| The web interface, its scripts and stylesheets | `WWCP_WebAPI/` |
| A charging node made of all of it | `WWCP_Node/` |
| Tests | `WWCP_Core_Tests/`, `WWCP_OverlayNetworking_Tests/` |

`WWCP_Node/` here is one small project. The repository
[WWCP_Node](https://github.com/OpenChargingCloud/WWCP_Node) is another thing:
what the programs of the Open Charging Cloud share.

HTTP, WebSockets and TLS come from
[Hermod](https://github.com/Vanaheimr/Hermod), COSE from
[COSE.NET](https://github.com/Vanaheimr/COSE.NET). Fix a defect in them there,
and do not work around it here.

## Build and test

This repository does not build on its own. Its siblings are referenced by
relative path and have to be checked out beside it:

- `WWCP_CoreData` and `WWCP_OverlayNetworking` need `Styx`, `Hermod`,
  `TOTP.NET`, `COSE.NET` and `MetrologicalCBOR.NET`.
- `WWCP_Core` and everything that references it, `WWCP_Core_Tests` included,
  also need [WWCP_POI](https://github.com/OpenChargingCloud/WWCP_POI). Not
  every repository that has this one as a submodule has that one too. Where it
  is missing, only the projects above build.

There is no solution file:

```sh
dotnet test WWCP_OverlayNetworking_Tests/WWCP_OverlayNetworking_Tests.csproj
dotnet test WWCP_Core_Tests/WWCP_Core_Tests.csproj
```

- `WWCP_Core_Tests` also has the tests of `WWCP_CoreData`: signatures,
  charging tickets, WebSockets and the networking node.
- **There is no CI here.** What you do not run, nobody runs before others
  pull it.
- Building `WWCP_WebAPI` needs Node.js. It runs `npm ci` itself, compiles the
  `.ts` and `.scss` files below `HTTPRoot/`, and embeds the result.

## Rules to keep

- **Many repositories compile against this one.** Before you rename or remove
  something public, search the ones you have for it, and say in the commit
  what they have to change.
- **A build that changed nothing leaves the working tree clean.**
  `WWCP_WebAPI/HTTPRoot/defaults/defaults.js` and its map are generated and
  committed, and the version of TypeScript decides their bytes. It is
  therefore pinned exactly, in `package.json`. The other `.js` files and the
  `.css` files are generated and ignored by git.
- **Never edit a generated `.js` or `.css` file**, but the source beside it.
- **A signature is over exact bytes.** Changing how a message is serialized
  breaks signatures that others made or will check.
- **What a peer sends is hostile until it is checked.** Parsers named
  `TryParse` return `false` and an error, and do not throw.
- **Private keys and passwords never go into a log** or a commit.

## Write tests

- Add a test that fails without the change, and see it fail.
- Parse what was serialized, and also reject what is malformed.
- Wait for what the test checks, with a generous limit, and not for a fixed
  time. Machines under load are slow.

## Style

Follow the code around you: framework type names (`String`, `UInt16`,
`Boolean`), parameters in PascalCase, aligned columns, `#region` blocks and XML
documentation on public members. New files start with the AGPL header of the
existing ones. A comment says why, not what.

## Prepare the change

- Keep a NuGet package at the version the sibling repositories have.
- Update [README.md](README.md) when it is affected.
- The subject of a commit says what is true now, the body says why.
- State which checks you ran and which you left out.
