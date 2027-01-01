import { dotnet } from "./_framework/dotnet.js"

let resume
const host = await dotnet.create()
host.setModuleImports("bridge", {
  interact: (message) =>
    new Promise((resolve) => {
      const event = JSON.parse(message)
      if (event.kind === "approval") resume = resolve
      else
        setTimeout(
          () => resolve(""),
          event.kind === "progress" ? 280 : event.to - event.from > 999 ? 650 : 30,
        )
      postMessage({ event })
    }),
})
const { Playground } = await host.getAssemblyExports("ElsaScript.Browser.dll")
self.onmessage = async ({ data }) => {
  if (data.answer) {
    resume?.(data.answer)
    resume = undefined
    return
  }
  const { id, kind, source, argument } = data
  try {
    const result = await Playground.Request(kind, source, argument)
    postMessage({ id, result: JSON.parse(result) })
  } catch (e) {
    postMessage({ id, result: { error: String(e) } })
  }
}
postMessage({ ready: true })
