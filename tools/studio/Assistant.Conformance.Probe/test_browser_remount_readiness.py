"""Chromium controls for the driver readiness race, not native Studio qualification."""
import json
from pathlib import Path
import subprocess
import unittest


class BrowserRemountReadinessTests(unittest.TestCase):
    def run_control(self, scenario, *, old_driver=False):
        tool = Path(__file__).resolve().parent
        source = (tool / "browser.mjs").read_text()
        start = source.index('  await expect(dock()).toHaveCount(0);', source.index('async function consumedIntentRemount'))
        end = source.index('  const bootstrap = page.waitForRequest', start)
        open_features = source.index('async function openFeatures()')
        actions = source[open_features:source.index('\n}\n', open_features) + 3] + source[start:end]
        if old_driver:
            actions = actions.replace('  await expect(page.getByRole("button", { name: "Assistant", exact: true })).toBeEnabled();\n', '')
        script = r'''
import assert from 'node:assert/strict';
import {createServer} from 'node:http';
import {createRequire} from 'node:module';
const require=createRequire(new URL('../../../studio/package.json',import.meta.url));
const {chromium,expect:baseExpect}=require('@playwright/test');
const expect=baseExpect.configure({timeout:1500});
const scenario=SCENARIO,oldDriver=OLD_DRIVER;
let connect,connected,featuresRequests=0;
const connectionSeen=new Promise(resolve=>connected=resolve);
const shell='<button aria-label="Search or jump to a page">Search</button>';
const html=`<!doctype html><body>${shell}<script>
const listed=${JSON.stringify(scenario!=='missing-features')};
document.addEventListener('click',event=>{
 if(event.target.ariaLabel!=='Search or jump to a page')return;
 document.body.insertAdjacentHTML('beforeend','<input role="combobox" aria-label="Page"><ul role="listbox"></ul>');
 document.querySelector('input').addEventListener('input',input=>{
  if(!listed||input.target.value!=='Features')return;
  document.querySelector('ul').innerHTML='<li role="option"><span>Features</span></li>';
  document.querySelector('li').onclick=()=>location.assign('/settings/feature-management?backend=owned');
 });
});
fetch('/connection').then(()=>{document.body.innerHTML='<button>Assistant</button>'+${JSON.stringify(shell)};});
</script>`;
const server=createServer((request,response)=>{
 if(request.url==='/connection'){connect=response;connected();return;}
 if(request.url==='/settings/feature-management?backend=owned'){featuresRequests++;response.end('Features');return;}
 response.setHeader('Content-Type','text/html');response.end(html);
});
await new Promise(resolve=>server.listen(0,'127.0.0.1',resolve));
const studio='http://127.0.0.1:'+server.address().port;
const browser=await chromium.launch({headless:true});
const realPage=await browser.newPage();realPage.setDefaultTimeout(1500);
let released=false;
const release=()=>{if(!released&&scenario!=='never-ready'){released=true;connect.end('{}');}};
// Hold the connection response until the driver either sees the ready launcher or opens
// search in the temporary shell. In the latter case, replace that shell before the driver's
// next action, which is the captured race.
const interactions={
 getByRole:(role,options)=>{
  if(role==='button'&&options.name==='Assistant')release();
  const locator=realPage.getByRole(role,options);
  if(role!=='button'||options.name!=='Search or jump to a page')return locator;
  return {click:async()=>{
   await locator.click();
   if(!released){release();await expect(realPage.getByRole('button',{name:'Assistant',exact:true})).toBeVisible();}
  }};
 }
};
const page=new Proxy(realPage,{get:(target,key)=>key in interactions?interactions[key]
 :typeof target[key]==='function'?target[key].bind(target):target[key]});
const dock=()=>realPage.getByRole('region',{name:'Assistant',exact:true});
const studioRoute=route=>studio+route+'?backend=owned';
const run=new (Object.getPrototypeOf(async function(){}).constructor)('page','dock','expect','studioRoute',ACTIONS);
try {
 await realPage.goto(studio+'/remount');await connectionSeen;
 const action=run(page,dock,expect,studioRoute);action.catch(()=>{});
 if(oldDriver||scenario!=='ready'){
  await assert.rejects(action);
  assert.equal(featuresRequests,0,'A missing ready shell or Features link must still fail.');
 }else{
  await action;assert.equal(featuresRequests,1);
  assert.equal(realPage.url(),studioRoute('/settings/feature-management'));
 }
 console.log(JSON.stringify({status:'passed',scenario,oldDriver,nativeStudioQualification:false}));
}finally{
 connect?.end();await browser.close();server.closeAllConnections();await new Promise(resolve=>server.close(resolve));
}
'''.replace("SCENARIO", json.dumps(scenario)).replace("OLD_DRIVER", json.dumps(old_driver)).replace("ACTIONS", json.dumps(actions))
        result = subprocess.run(["node", "--input-type=module", "-e", script], cwd=tool,
                                capture_output=True, text=True, timeout=30)
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(json.loads(result.stdout)["status"], "passed")

    def test_replacement_shell_is_ready_before_searching(self):
        self.run_control("ready")

    def test_old_driver_loses_its_search_in_the_replacement_shell(self):
        self.run_control("ready", old_driver=True)

    def test_absent_ready_shell_and_absent_features_still_fail(self):
        for scenario in ("never-ready", "missing-features"):
            with self.subTest(scenario=scenario):
                self.run_control(scenario)


if __name__ == "__main__":
    unittest.main()
