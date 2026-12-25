# Decisions tools

`generate-decisions-migrations.sh <MigrationName> [Sqlite|PostgreSql|SqlServer|MySql]` scaffolds one provider migration through the normal shared tooling. It refuses replacing a retained migration name or redirecting the output.

To run the Decisions browser journey:

```sh
python3 tools/ux-acceptance/run.py --journey 'business decisions authoring and explanations' --output /tmp/decisions-studio-evidence
```
