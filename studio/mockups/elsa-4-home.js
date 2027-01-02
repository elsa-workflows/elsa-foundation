const $ = selector => document.querySelector(selector);
const $$ = selector => [...document.querySelectorAll(selector)];
const euro = n => `€${n.toLocaleString('en-GB')}`;

const menu = $('#menu');
menu.onclick = () => menu.setAttribute('aria-expanded', menu.getAttribute('aria-expanded') !== 'true');
$('#navigation').onclick = () => menu.setAttribute('aria-expanded', false);
document.addEventListener('keydown', event => {
  if (event.key === 'Escape' && menu.getAttribute('aria-expanded') === 'true') {
    menu.setAttribute('aria-expanded', false);
    menu.focus();
  }
});

function switcher(selector, show) {
  const buttons = $$(`${selector} button`);
  buttons.forEach((button, index) => {
    button.onclick = () => {
      buttons.forEach(item => item.setAttribute('aria-pressed', item === button));
      show(index, button);
    };
  });
  buttons[0].onclick();
}

switcher('#screens', (i, button) => {
  const description = [
    'Set the text for a Write Line activity on the designer canvas.',
    'Review the workflow before publishing a version.',
    'Start a run from a published executable.',
    'Inspect a completed run in the activity timeline.'
  ][i];
  $('#capture').alt = `Elsa Studio preview: ${description} Open full-size screenshot.`;
  $('#full').href = $('#capture').src = `../../website/docs/assets/elsa4/elsa4-${button.dataset.view}_studio-7cb2f2c2_act-4.0.5-preview.png`;
  $('#caption').textContent = `Studio preview · ${description} Open image to enlarge ↗`;
});

const models = [
  ['Preview · Runs today', 'Route the expense by amount. Complete it immediately or wait for a manager’s answer.',
    'M78 90H196Q218 90 218 68V62Q218 40 240 40H400 M196 90Q218 90 218 112V118Q218 140 240 140H400',
    [['Expense',72,90],['Approve',398,40],['Review',398,140]]],
  ['Authoring & XML · No execution in 4.0', 'Draw a gateway, exchange the process as BPMN XML and review it with your team.',
    'M42 90H116L158 48L200 90L158 132L116 90 M158 48V30H340 M158 132V150H340 M147 79l22 22m0-22-22 22',
    [['Review',345,30],['Pay',345,150]], '<circle cx="28" cy="90" r="16"/>'],
  ['Concept · Data pipeline', 'Extract receipt lines, normalize currencies and load the results into a ledger. This illustrates an ETL model, not a shipped runtime.',
    'M70 90H410', [['Extract',72,90],['Transform',240,90],['Load',408,90]]],
  ['Agent concept · Optional AI modules', 'Let an agent consult a policy tool, check the result and decide whether it needs another tool. Keep approval separate.',
    'M65 90H410 M410 112V143Q410 158 395 158H255Q240 158 240 143V112',
    [['Receipt',72,90],['Agent',240,90],['Policy tool',408,90]]],
  ['Extension contract · Architecture', 'Define how your model reads messages, updates its own state and schedules work. The foundation handles durable delivery.',
    'M72 90H408', [['Inbox',72,90],['Your model',240,90],['Commit',408,90]]]
];
switcher('#models-switch', i => {
  const [status, description, path, nodes, extra = ''] = models[i];
  $('#model').innerHTML = `<svg viewBox="0 0 480 180" aria-hidden="true">
    <g fill="white" stroke="var(--accent)" stroke-width="1.5"><path fill="none" d="${path}"/>${extra}
    ${nodes.map(([,x,y]) => `<rect x="${x-63}" y="${y-25}" width="126" height="50" rx="11"/>`).join('')}</g>
    ${nodes.map(([name,x,y]) => `<text x="${x}" y="${y+6}">${name}</text>`).join('')}</svg>
    <small>${status}</small><p>${description}</p>`;
});

const formats = [
  ['C# · Inside ExpenseReview.Build in the downloadable project.',
    ['var route = workflow.CheckPolicy(', '    amount: workflow.From(e => e.Amount),\n    limit: workflow.From(e => e.Limit));', 'workflow.Return(route.Result);'], [1,0,2]],
  ['JSON · Illustrative policy data, not a Studio import file.',
    ['{\n  "input": ["amount", "limit"],', '  "activity": "Expenses.CheckPolicy",', '  "output": "route"\n}']],
  ['YAML · A possible input to your own generator, not a built-in loader.',
    ['input: [amount, limit]', 'activity: Expenses.CheckPolicy', 'output: route']],
  ['Custom DSL · An example vocabulary for a domain-specific compiler.',
    ['read expense, limit', 'check policy against limit', 'return route']]
];
let highlighted = '1';
function highlight(step) {
  highlighted = step;
  $$('[data-step]').forEach(item => item.classList.toggle('active', item.dataset.step === step));
}
for (const event of ['pointerover', 'focusin', 'click']) {
  $('.source').addEventListener(event, e => {
    if (e.target.hasAttribute('data-step')) highlight(e.target.dataset.step);
  });
}
switcher('#formats', i => {
  const [note, lines, mapping = [0,1,2]] = formats[i];
  $('#format-note').textContent = note;
  $('#snippet').replaceChildren(...lines.map((line, index) => {
    const button = document.createElement('button');
    button.dataset.step = mapping[index];
    button.textContent = line;
    return button;
  }));
  highlight(highlighted);
});

$$('[data-copy]').forEach(button => {
  button.onclick = async () => {
    const source = document.getElementById(button.dataset.copy);
    const value = source.id === 'snippet' ? [...source.children].map(line => line.textContent).join('\n') : source.textContent;
    try {
      await navigator.clipboard.writeText(value);
      button.textContent = 'Copied';
    } catch {
      window.prompt('Copy this example:', value);
    }
    setTimeout(() => button.textContent = 'Copy', 1600);
  };
});

switcher('#modes', i => {
  const [saved, description] = [
    [[3], 'Balanced saves at waits, completion and after bounded work. A crash may repeat steps since the last save.'],
    [[0,1,2,3], 'Durable saves after every activity. A restart picks up at the last completed activity.'],
    [[], 'Ephemeral can finish in memory without a run record. A crash can lose that work. Faults and longer waits still save state.']
  ][i];
  $('#commits').innerHTML = `<div class="track">${['Read','Check','Route','Finish'].map((name,j) =>
    `<span class="${saved.includes(j) ? 'active' : ''}">${name}</span>`).join('')}</div>
    <small>Short, successful run · ${saved.length} saved checkpoint${saved.length === 1 ? '' : 's'} shown in rose</small><p>${description}</p>`;
});

switcher('#hosts', i => {
  const [parts, description, label, path] = [
    [['.NET app','Elsa','SQLite'], 'Register Elsa in your application and run C# workflows in process. To connect Studio in this preview, use a separate server.', 'Embed Elsa', 'hosts/src/Hosting/Elsa.Hosting/README.md'],
    [['Studio','Elsa Server','PostgreSQL'], 'Give Studio and other clients an API. Choose the modules, identity and storage your host needs.', 'Build from source', 'docs/contributing/backend-source-quickstart.md'],
    [['Studio','Server','PostgreSQL'], 'Try a matching set of preview images locally with Docker Compose. Start with an empty database for each preview.', 'Run the containers', 'docs/try-a-preview.md']
  ][i];
  $('#host').innerHTML = `<div class="actions">${parts.join(' <em>→</em> ')}</div><p>${description}</p>
    <a class="text" href="https://github.com/elsa-workflows/elsa-foundation/blob/main/${path}">${label} ↗</a>`;
});

// The policy editor and assistant change the next run, never a historical decision.
const amount = $('#amount');
const limit = $('#limit');
let proposal = 'draft';
let assistant = false;
let run;
function reset() {
  run = { phase:'ready', hours:0, log:[], version:proposal === 'applied' ? 2 : 1 };
  render();
}
function record(description) {
  run.log.push([run.hours, description]);
}
function start() {
  run = { phase:'manager', hours:0, log:[], version:proposal === 'applied' ? 2 : 1 };
  record(`Submitted ${euro(+amount.value)} · limit ${euro(+limit.value)}`);
  if (+amount.value <= +limit.value) finish('Auto-approved');
  else record('Assigned to manager');
  render();
}
function finish(outcome) {
  run.phase = 'done';
  run.outcome = outcome;
  record(outcome);
}
function decide(approved) {
  if (approved && run.phase === 'manager' && run.version === 2 && +amount.value > 5000) {
    run.phase = 'finance';
    record('Manager approved · sent to finance');
  } else {
    finish(`${approved ? 'Approved' : 'Rejected'} by ${run.phase}`);
  }
  render();
}
function startReview() {
  if (+amount.value <= +limit.value) amount.value = +limit.value + 250;
  start();
}
function advance(hours) {
  run.hours += hours;
  record(hours ? `Still waiting for ${run.phase}` : `Server restarted · ${run.phase} task restored`);
  render();
}
function delivery(failed) {
  run.phase = failed ? 'incident' : 'recovered';
  record(failed ? 'Notify requester · 503 Service unavailable' : 'Retry succeeded · notification delivered');
  render();
}
amount.oninput = reset;
limit.onchange = start;

function actions(id, items) {
  const container = document.getElementById(`${id}-actions`);
  const focus = [...container.children].indexOf(document.activeElement);
  container.replaceChildren(...items.map(([title, action, style = 'primary']) => {
    const link = typeof action === 'string';
    const item = document.createElement(link ? 'a' : 'button');
    if (link) item.href = action;
    else item.onclick = action;
    item.className = style;
    item.textContent = title;
    return item;
  }));
  if (focus >= 0) (container.children[focus] || container.firstElementChild)?.focus({preventScroll:true});
}
function elapsed(hours) {
  if (hours < 24) return `${hours}h`;
  return `${Math.floor(hours/24)}d${hours%24 ? ` ${hours%24}h` : ''}`;
}
function render() {
  const automatic = +amount.value <= +limit.value;
  const ready = run.phase === 'ready';
  const waiting = ['manager','finance'].includes(run.phase);
  const status = ready ? `${automatic ? 'Up to' : 'Over'} ${euro(+limit.value)} · ${automatic ? 'Auto-approve' : 'Manager review'}`
    : waiting ? `Waiting for ${run.phase} approval` : run.outcome;
  $$('[data-amount]').forEach(value => value.textContent = euro(+amount.value));
  amount.setAttribute('aria-valuetext', euro(+amount.value));
  $('#command').textContent = `dotnet run --project studio/mockups/ExpenseReview -- ${amount.value} ${limit.value}`;
  $('#summary').textContent = status;
  $('#auto').classList.toggle('active', automatic);
  $('#manual').classList.toggle('active', !automatic);
  $('#reviewer').textContent = run.phase === 'finance' ? 'Finance review' : 'Manager review';
  const vote = [['Approve', () => decide(true)], ['Reject', () => decide(false), 'outline']];
  const history = ['View run ↓', '#history', 'text'];
  const startAction = ['Run workflow →', start];
  actions('hero', ready ? [startAction] : waiting ? [...vote, history] : [['Run again', start], history]);

  $('#elapsed').textContent = elapsed(run.hours);
  $$('.timeline span').forEach((dot, i) => dot.classList.toggle('active', !ready && [true,!automatic,!waiting][i]));
  $('#time-status').textContent = waiting ? run.log.at(-1)[1] : ready ? 'Start a review to try a restart.' : status;
  actions('time', waiting ? [['+1 hour', () => advance(1), 'outline'], ['+1 day', () => advance(24), 'outline'],
    ['+30 days', () => advance(720), 'outline'], ['Restart server', () => advance(0)]]
    : [[automatic ? `Try ${euro(+limit.value + 250)} instead` : 'Start a review', startReview]]);
  $('#assignee').textContent = waiting ? (run.phase === 'finance' ? 'Finance' : 'Manager') : 'Inbox';
  $('#task-status').textContent = ready ? `Not submitted · ${status}` : status;
  actions('task', ready ? [startAction] : waiting ? vote : [['New review', startReview], history]);
  $('#version').textContent = `Version ${run.version}`;
  $('#events').innerHTML = ready ? '<li>Ready to submit.</li>' : run.log.map(([hours, event]) =>
    `<li><time>${elapsed(hours)}</time>${event}</li>`).join('');
  $('#events').scrollTop = $('#events').scrollHeight;
  const next = { ready:startAction, manager:['Review task ↑','#tasks'], finance:['Review task ↑','#tasks'],
    done:['Simulate outage', () => delivery(true)], incident:['Retry notification', () => delivery(false)], recovered:['Start new run', start] };
  actions('history', [next[run.phase]]);
  renderAgent();
}

function renderAgent() {
  if (!assistant) {
    $('#prompt').textContent = '“Does this receipt need approval?”';
    $('#reply').textContent = `The receipt is for ${euro(+amount.value)}. The policy tool returned a limit of ${euro(+limit.value)}. ` +
      (+amount.value <= +limit.value ? 'The automatic route applies.' : 'A manager must sign off.') + ' I can recommend a route, but I can’t release funds.';
    actions('ai', [['Open Studio Assistant', () => $('#ai button:last-child').click(), 'text']]);
    return;
  }
  $('#prompt').textContent = '“Add a second approval for expenses over €5,000.”';
  $('#reply').textContent = {
    draft:'I can add a finance review after the manager signs off. Would you like to see the change?',
    preview:'Proposed: Manager approval → if above €5,000 → Finance approval. Rejections still end the run.',
    applied:'Version 2 is ready for new runs. Test with €6,000 and approve as a manager to see the finance task.'
  }[proposal];
  function change(state) {
    proposal = state;
    if (run.phase === 'ready') reset();
    else renderAgent();
  }
  actions('ai', {
    draft:[['Preview change', () => change('preview')]],
    preview:[['Apply change', () => change('applied')], ['Discard', () => change('draft'), 'text']],
    applied:[['Test €6,000', () => { amount.value = 6000; start(); location.hash = 'tasks'; }], ['Undo', () => change('draft'), 'text']]
  }[proposal]);
}
reset();
switcher('#ai', i => { assistant = i === 1; renderAgent(); });

// Mirrored petal tiles dissolve into the same white paper at both ends.
const petal = new Path2D('M-.94 .94 Q-1 -1 .94 -.94 Q1 1 -.94 .94Z');
const paint = new ResizeObserver(entries => {
  for (const {target, contentRect:{width, height}} of entries) {
    const scale = Math.min(2, devicePixelRatio);
    target.width = Math.round(width * scale);
    target.height = Math.round(height * scale);
    const ctx = target.getContext('2d');
    const pitch = width < 500 ? 10 : 14;
    const brand = $('.brand').getBoundingClientRect();
    for (let row = 0; row*pitch < height; row++) {
      for (let col = 0; col*pitch < width; col++) {
        const x = (col+.5)*pitch, y = (row+.5)*pitch;
        const t = x/width + y/height;
        if (t >= 1) continue;
        const dx = (x - brand.left - brand.width/2) / (brand.width * .72);
        const dy = (y - brand.top - scrollY - brand.height/2) / brand.height;
        ctx.globalAlpha = target.parentElement === document.body ? 1 - .98*Math.exp(-(dx*dx + dy*dy)) : 1;
        const size = scale * pitch * (.06 + .51*(1-t)**1.8);
        ctx.setTransform(col%2 ? -size : size, 0, 0, row%2 ? -size : size, x*scale, y*scale);
        ctx.fillStyle = `rgba(${186+100*t},${21+130*t},${87+56*t},${(1-t)**2})`;
        ctx.fill(petal);
      }
    }
  }
});
$$('.blossoms').forEach(canvas => paint.observe(canvas));