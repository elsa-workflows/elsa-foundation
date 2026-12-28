# Upgrade check

Checks that a newer version of Elsa goes on with the databases of an older one, in the state that a cluster leaves behind when
the power fails: runs in the middle of their work, waiting for people, events and timers. Save the databases of every release
that others upgrade from, and check each newer version against them.

You need Linux with Docker, the .NET SDK and Python 3. All containers and keys are made for this check only.

## Save the databases of a version

Check out the commit of the version, and use its Essentials image, a published one or one
[built from your checkout](../../docker/profiles/README.md#build-essentials-from-your-checkout).

```bash
python3 tools/upgrade/make_database.py --image elsaworkflows/elsa-essentials-host:4.0.0 --output elsa-4.0.0
```

It takes five minutes. The [endurance test](../endurance/README.md) puts three hosts to work on PostgreSQL without breaking
anything, and the script adds what that test doesn't use: folders, tags, views, a secret, user tasks, a restored version and
a reusable activity. Then all hosts freeze at once, and both databases are saved: `elsa.sql.gz` and `engine.sql.gz`. Beside them
are the settings of the hosts and `facts.json`, which says what to look for later. The findings that the endurance test prints
come from a run that fails on purpose, and from being ended.

Keep the whole folder. `hosts.env` holds the key that the secrets in the database are encrypted with.

## Check a newer version

```bash
python3 tools/upgrade/check_upgrade.py --image <newer Essentials image> --database elsa-4.0.0
```

One host of the newer version starts on a copy of the databases, and migrates them. The check passes when

- the library, the secret and the open user tasks are there;
- every unfinished run completes, or is cancelled if its caller asked for that, and every run that had ended keeps its status;
- old workflows run again, started by hand or by an event, and so does a new one.

It takes one to eight minutes, and the exit code is 0 when it passes. The log of the host is in `host.log`, unless `--log` names
another file.

It judges how runs end, not each step on the way: that a repeated step keeps its key and its results is what the endurance test
checks, and with `--upgradeTo` it does so while old and new hosts work side by side. It doesn't cover SQL Server and MySQL.
