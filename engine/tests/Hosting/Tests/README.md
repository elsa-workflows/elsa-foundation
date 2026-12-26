# Workflow engine host tests

The tests compose publication, runtime artifacts, test scopes and trigger delivery with the engine's real storage.
The SQLite cases always run. The PostgreSQL cases need a server and are skipped without one: set
`ENGINE_HOST_TEST_POSTGRES` to a connection string that may create and drop databases. Each test then uses a
database of its own.
