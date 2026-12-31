// Some locally packed dependencies embed their build directory in a CodeView
// debug record. Keep only the PDB basename in the static copy, preserving offsets.
import { readFileSync, readdirSync, writeFileSync } from "node:fs"
import { createHash } from "node:crypto"
import { join } from "node:path"

const dir = process.argv[2]
const boot = join(dir, "dotnet.js")
let manifest = readFileSync(boot, "utf8")
const digest = (data) => "sha256-" + createHash("sha256").update(data).digest("base64")
for (const name of readdirSync(dir).filter((x) => x.endsWith(".wasm"))) {
  const path = join(dir, name)
  const data = readFileSync(path)
  const before = digest(data)
  for (let offset = data.indexOf("RSDS"); offset >= 0; offset = data.indexOf("RSDS", offset + 4)) {
    const start = offset + 24
    const end = data.indexOf(0, start)
    if (end < start || end - start > 4096) continue
    const debugPath = data.toString("utf8", start, end)
    if (!/^(?:[A-Za-z]:)?[\\/][^\x00-\x1F]+\.pdb$/i.test(debugPath)) continue
    data.fill(0, start, end)
    data.write(debugPath.split(/[\\/]/).at(-1), start)
  }
  if (before === digest(data)) continue
  if (!manifest.includes(before)) throw Error("Missing browser manifest entry for " + name)
  manifest = manifest.replaceAll(before, digest(data))
  writeFileSync(path, data)
}
writeFileSync(boot, manifest)
