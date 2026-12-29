# Workflow engine host tests

The tests compose publication, runtime artifacts, test scopes and trigger delivery with the engine's real storage.
The SQLite cases always run. The other cases need a database server and are skipped without one: set
`ENGINE_HOST_TEST_SERVER` to a connection string that may create and drop databases. The server is PostgreSQL, unless
`ENGINE_HOST_TEST_PROVIDER` is `SqlServer` or `MySql`. Each test then uses a database of its own.
