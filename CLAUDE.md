# Notes for Claude

## Design document

This mod has a design document in Claude Docs:
https://claude.ai/artifact/Da4Abuq3kwUHkTrhz9dagK ("FoliageVision — Design Document").

Whenever you change the mod's behaviour, tuning values or structure, update the design document in the
same piece of work: read the doc first (the owner edits it too), change only the sections affected
(Overview, Background, Architecture, Suspicion meter, Foliage detection, State and data, Design history,
Limitations, Roadmap, Glossary), and add the change to the Design history table. Keep the README's
"What This Mod Does" section in step as well.

The owner is learning C# and modding and has a PLC background: explain the why behind changes, and use
PLC comparisons where they fit.

## Building

The project references DLLs from a local SPT 4.1.6 install (`D:\Spt 4.1.6\...`), so it cannot be built
in a cloud session. Check new code against SAIN's source by hand and tell the owner it is untested.
