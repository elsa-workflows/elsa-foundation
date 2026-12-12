# Tasks: Native Log activity (spec 1254)

- [x] T001 `Log` activity and `LogTemplate` in `Elsa.Activities.Primitives`; PublicAPI file.
- [x] T002 `LogActivityOnKernelTests` (stories 1 and 2, edge cases), with Log run as an installed activity.
- [x] T003 Contract snapshot, any catalog-wide test the new activity trips.
- [x] T004 Kernel: Log is not in the left-out set, so a kernel host runs it as an installed activity; the count in the checks; kernel host tests.
- [x] T005 Elsa 3 map entry, the two warning codes, narrowed-input warning, SinkNames refusal text, code table.
- [x] T006 Mapping tests: surface fixture, FR-014 rows, the finish-line shape.
- [x] T007 Integration test: `acme` fixture converts, publishes, runs, entries captured.
- [x] T008 Docs: Primitives README, member map, diagnostic codes, Mapping README, kernel pages.
- [x] T009 `python tools/ci/local_tests.py`; review rounds until clean; Status Implemented; merge.
