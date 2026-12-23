"""Package a local demo through a temporary Git repository. The only remote is a folder."""
from pathlib import Path
import json
import os
import shutil
import subprocess
import sys
import tempfile

root = Path(__file__).resolve().parent
cli = root / "elsascript-cli.dll"
if not cli.exists():
    cli = root / "Runner/bin/Release/net10.0/elsascript-cli.dll"
if len(sys.argv) not in (2, 3, 4):
    sys.exit("python3 demo_release.py NEW.elsapack [WORKFLOWS_DIR] [CLI_DLL]")
output = Path(sys.argv[1]).resolve()
if output.exists():
    sys.exit("Choose a new package filename.")
source = Path(sys.argv[2]).resolve() if len(sys.argv) > 2 else root / "Demo/Workflows"
if len(sys.argv) > 3:
    cli = Path(sys.argv[3]).resolve()
env = {k:v for k,v in os.environ.items() if not k.startswith("GIT_")}
env.update(GIT_CONFIG_GLOBAL=os.devnull, GIT_CONFIG_NOSYSTEM="1", GIT_ALLOW_PROTOCOL="file",
           GIT_AUTHOR_NAME="ElsaScript", GIT_AUTHOR_EMAIL="demo@example.invalid",
           GIT_COMMITTER_NAME="ElsaScript", GIT_COMMITTER_EMAIL="demo@example.invalid")
with tempfile.TemporaryDirectory() as tmp:
    repo = Path(tmp) / "app"
    folder = repo / "Workflows"
    folder.mkdir(parents=True)
    for file in source.iterdir():
        if file.suffix in (".elsa", ".json") and file.is_file() and not file.is_symlink():
            shutil.copyfile(file, folder / file.name)

    def invoke(*args):
        return subprocess.check_output(args,cwd=repo,env=env,text=True).strip()

    invoke("git","init","-q","--bare","-b","main","../remote.git")
    invoke("git","init","-q","-b","main")
    invoke("git","remote","add","origin","../remote.git")
    invoke("git","add","Workflows")
    invoke("git","commit","-qm","Sample application")
    invoke("git","tag","-a","v4.2.0","-m","Application release")
    invoke("git","push","-q","origin","HEAD:main","refs/tags/v4.2.0")
    for action in ("pack","publish"):
        receipt = json.loads(invoke("dotnet",cli,"release",action,"Workflows","--initialize",
                                    "--app-tag","v4.2.0","--package",output))
    invoke("dotnet",cli,"release","inspect",output,"--sha256",receipt["artifactSha256"])
    print(json.dumps(receipt,indent=2))
