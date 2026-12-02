(function () {
  "use strict";
  var report = JSON.parse(document.getElementById("report-data").textContent);
  var categories = { mustFix: "Must fix", reconsider: "Reconsider", takeIntoAccount: "Take into account" };
  var categoryOrder = ["mustFix", "reconsider", "takeIntoAccount"];
  var bucketNames = { "convert-as-is": "Convert as is", "convert-with-adjustments": "Needs adjustments", incompatible: "Incompatible" };
  var kindNames = { activity: "Activity", "javascript-function": "JavaScript function", "variable-type": "Variable type", "storage-driver": "Storage driver" };
  var stages = { input: "Input", conversion: "Conversion", import: "Import", publish: "Publishing", export: "Export" };
  var summary = report.summary;
  var definitions = report.definitions.map(function (definition, index) {
    return { data: definition, key: "workflow-" + index, counts: counts(definition.findings), search: JSON.stringify(definition).toLowerCase() };
  });
  var lookup = new Map();
  definitions.forEach(function (item) {
    [item.data.definitionId, item.data.sourceVersionId].forEach(function (key) {
      if (!lookup.has(key)) lookup.set(key, []);
      lookup.get(key).push(item);
    });
  });
  var findings = [];
  definitions.forEach(function (item) {
    item.data.findings.forEach(function (finding) { findings.push({ finding: finding, definition: item, source: "workflow" }); });
  });
  report.inputFindings.forEach(function (item) { findings.push({ finding: item.finding, source: "input", file: item.file }); });
  report.runFindings.forEach(function (finding) { findings.push({ finding: finding, source: "run" }); });
  findings.forEach(function (entry) {
    var context = entry.definition ? titleName(entry.definition) + " " + entry.definition.data.definitionId + " " + entry.definition.data.sourceVersionId : entry.file || "";
    entry.search = (JSON.stringify(entry.finding) + " " + context).toLowerCase();
  });
  var routineCount = findings.filter(function (entry) { return routine(entry.finding); }).length;
  var titles = {
    overview: ["Migration overview", "Understand the result, then focus on the work that moves your migration forward."],
    workflows: ["Workflows", "Find a definition, review its findings, and follow the steps needed to migrate it."],
    findings: ["Findings", "Read what needs to change, why it matters, and how to resolve it."],
    components: ["Custom components", "See the activities, functions and types your workflow collection depends on."],
    run: ["Run details", "Inspect the run options, selected versions and host composition behind this report."]
  };
  var activeView = Object.prototype.hasOwnProperty.call(titles, location.hash.slice(1)) ? location.hash.slice(1) : "overview";
  var state = {
    workflowQuery: "", workflowStatus: "all", workflowBucket: "all", workflowSort: "priority",
    findingQuery: "", findingCategory: "all", findingSource: "all", findingCode: "", findingComponent: "", findingMessage: "",
    showRoutine: false, findingPage: 0, componentQuery: "", componentKind: "all"
  };
  var expanded = new Set();
  var navButtons = {};

  // All report text is inserted as text, including messages, paths and component names.
  function el(tag, text, cls) {
    var node = document.createElement(tag);
    if (text !== undefined && text !== null) node.textContent = String(text);
    if (cls) node.className = cls;
    return node;
  }
  function add(parent, child) {
    parent.appendChild(child);
    // Preserve disclosure semantics when a summary uses a custom visual layout.
    if (child.tagName === "SUMMARY" && parent.tagName === "DETAILS") {
      child.setAttribute("role", "button");
      child.setAttribute("aria-expanded", String(parent.open));
      parent.addEventListener("toggle", function () { child.setAttribute("aria-expanded", String(parent.open)); });
    }
    return child;
  }
  function button(label, action, cls) {
    var node = el("button", label, cls === undefined ? "button" : cls);
    node.type = "button"; node.addEventListener("click", action); return node;
  }
  function badge(label, tone) { return el("span", label, "badge" + (tone ? " " + tone : "")); }
  function titleName(item) { return item.data.name || item.data.definitionId; }
  function routine(finding) { return finding.routine === true && finding.category === "takeIntoAccount"; }
  function counts(list) {
    var result = { mustFix: 0, reconsider: 0, takeIntoAccount: 0 };
    list.forEach(function (finding) { if (Object.prototype.hasOwnProperty.call(result, finding.category)) result[finding.category]++; });
    return result;
  }
  function plural(value, singular, other) { return value + " " + (value === 1 ? singular : other || singular + "s"); }
  function tone(category) { return { mustFix: "red", reconsider: "amber", takeIntoAccount: "blue" }[category] || ""; }
  function metadata(parent, entries) {
    var grid = add(parent, el("dl", null, "metadata-grid"));
    entries.forEach(function (entry) {
      var row = add(grid, el("div")); add(row, el("dt", entry[0]));
      add(add(row, el("dd")), entry[1] instanceof Node ? entry[1] : el("span", entry[1] === null || entry[1] === undefined ? "—" : entry[1]));
    });
  }
  function searchBox(parent, label, placeholder, value, onInput) {
    var input = add(add(parent, el("div", null, "search")), el("input"));
    input.type = "search"; input.setAttribute("aria-label", label); input.placeholder = placeholder; input.value = value;
    input.addEventListener("input", function () { onInput(input.value); });
  }
  function select(parent, label, options, value, onChange) {
    var control = add(parent, el("select")); control.setAttribute("aria-label", label);
    options.forEach(function (option) { var node = add(control, el("option", option[1])); node.value = option[0]; });
    control.value = value; control.addEventListener("change", function () { onChange(control.value); });
  }
  function segments(parent, label, options, value, onChange) {
    var group = add(parent, el("div", null, "segments")); group.setAttribute("role", "group"); group.setAttribute("aria-label", label);
    options.forEach(function (option) {
      var control = add(group, button(option[1], function () {
        Array.from(group.children).forEach(function (child) { child.setAttribute("aria-pressed", String(child === control)); });
        onChange(option[0]);
      }, ""));
      control.setAttribute("aria-pressed", String(option[0] === value));
    });
  }
  function empty(parent, heading, message, reset) {
    var box = add(parent, el("div", null, "empty"));
    add(box, el("div", "⌕", "empty-icon")).setAttribute("aria-hidden", "true");
    add(box, el("h2", heading)); add(box, el("p", message));
    if (reset) add(box, button("Clear filters", reset, "button primary"));
  }
  function panel(parent, heading, description) {
    var box = add(parent, el("section", null, "panel"));
    var text = add(add(box, el("div", null, "panel-head")), el("div"));
    add(text, el("h2", heading)); if (description) add(text, el("p", description));
    return box;
  }
  function note(parent, heading, message, kind, action, label) {
    var box = add(parent, el("div", null, "notice " + kind));
    add(box, el("span", kind === "warning" ? "!" : "i", "notice-icon")).setAttribute("aria-hidden", "true");
    var body = add(box, el("div")); add(body, el("strong", heading)); add(body, el("p", message));
    if (action) add(box, button(label, action));
  }
  function workflowLink(parent, key) {
    var targets = lookup.get(key);
    if (!targets || !targets.length) { add(parent, el("code", key)); return; }
    targets.forEach(function (item) {
      add(parent, button(titleName(item) + (targets.length > 1 ? " · v" + item.data.version : ""), function () { openWorkflow(item); }, "button link"));
    });
  }
  function openWorkflow(item) {
    state.workflowQuery = ""; state.workflowStatus = "all"; state.workflowBucket = "all"; expanded.add(item.key);
    navigate("workflows");
    var target = document.getElementById(item.key);
    if (target) { target.open = true; target.scrollIntoView({ block: "start" }); target.querySelector("summary").focus({ preventScroll: true }); }
  }
  function resetFindingState() {
    state.findingQuery = ""; state.findingCategory = "all"; state.findingSource = "all"; state.findingCode = "";
    state.findingComponent = ""; state.findingMessage = ""; state.findingPage = 0; state.showRoutine = false;
  }
  function openFindings(options) {
    resetFindingState(); Object.keys(options || {}).forEach(function (key) { state[key] = options[key]; }); navigate("findings");
  }
  function resetWorkflows() {
    state.workflowQuery = ""; state.workflowStatus = "all"; state.workflowBucket = "all"; state.workflowSort = "priority"; renderView();
  }
  function resetFindings() { resetFindingState(); renderView(); }
  function navigate(view) {
    activeView = view; if (location.hash !== "#" + view) location.hash = view;
    renderView(); window.scrollTo(0, 0); content.querySelector("h1").focus({ preventScroll: true });
  }
  function findingCard(parent, entry, showContext) {
    var finding = entry.finding;
    var card = add(parent, el("article", null, "finding category-" + (Object.prototype.hasOwnProperty.call(categories, finding.category) ? finding.category : "unknown")));
    var top = add(card, el("div", null, "finding-top"));
    add(top, badge(categories[finding.category] || finding.category, tone(finding.category))); add(top, el("code", finding.code));
    if (finding.publishStoppedHere) add(top, badge("Publishing stopped here", "red"));
    if (routine(finding)) add(top, badge("Routine note"));
    if (showContext) {
      var context = add(card, el("div", null, "finding-context"));
      if (entry.definition) add(context, button(titleName(entry.definition) + " · v" + entry.definition.data.version, function () { openWorkflow(entry.definition); }, "button link"));
      else add(context, el("span", entry.source === "input" ? entry.file : "Shared run finding"));
    }
    add(card, el("h3", finding.message));
    if (finding.guidance) {
      var remediation = add(card, el("div", null, "remediation")); add(remediation, el("strong", "How to resolve")); add(remediation, el("span", finding.guidance));
    }
    var detail = add(card, el("details", null, "technical")); add(detail, el("summary", "Technical details"));
    var fields = [["Stage", stages[finding.stage] || finding.stage], ["Severity", finding.severity]];
    if (finding.path) fields.push(["Source path", el("code", finding.path)]);
    if (finding.nodeId) fields.push(["Node", el("code", finding.nodeId)]);
    if (finding.componentKind) fields.push(["Component", (kindNames[finding.componentKind] || finding.componentKind) + ": " + finding.componentName]);
    if (finding.remedy) fields.push(["Required action", { "build-component": "Build or register the component", "patch-definition": "Update the source definition", none: "Redesign or decide how to proceed" }[finding.remedy] || finding.remedy]);
    metadata(detail, fields);
  }

  var app = document.getElementById("app");
  add(app, button("Skip to report", function () { content.querySelector("h1").focus(); }, "skip-link"));
  var shell = add(app, el("div", null, "shell"));
  var sidebar = add(shell, el("aside", null, "sidebar"));
  var brand = add(sidebar, el("div", null, "brand"));
  var mark = add(brand, el("img", null, "brand-icon")); mark.alt = "";
  mark.setAttribute("src", "data:image/png;base64,/*ELSA_ICON_BASE64*/");
  var brandText = add(brand, el("div")); add(brandText, el("strong", "Elsa")); add(brandText, el("span", "Migration report"));
  add(sidebar, el("div", "Explore this run", "nav-label"));
  var nav = add(sidebar, el("nav", null, "nav")); nav.setAttribute("aria-label", "Report sections");
  [
    ["overview", "Overview", "◫", null], ["workflows", "Workflows", "▤", summary.definitions],
    ["findings", "Findings", "!", findings.filter(function (entry) { return !routine(entry.finding); }).length],
    ["components", "Components", "◇", report.components.length], ["run", "Run details", "≡", null]
  ].forEach(function (item) {
    var control = add(nav, button(null, function () { navigate(item[0]); }, ""));
    add(control, el("span", item[2], "nav-icon")).setAttribute("aria-hidden", "true"); add(control, el("span", item[1]));
    if (item[3] !== null) add(control, el("span", item[3], "nav-count"));
    navButtons[item[0]] = control;
  });
  var footer = add(sidebar, el("div", null, "sidebar-footer"));
  add(footer, el("strong", "Elsa 3 → Elsa 4")); add(footer, el("span", "A local, self-contained report"));
  var workspace = add(shell, el("div", null, "workspace")); var topbar = add(workspace, el("header", null, "topbar"));
  var breadcrumb = add(topbar, el("div", null, "breadcrumb")); add(breadcrumb, el("span", "Elsa 3 → 4")); add(breadcrumb, el("span", "/"));
  var crumb = add(breadcrumb, el("strong", "Overview")); var actions = add(topbar, el("div", null, "top-actions"));
  var theme = add(actions, button("◐", function () {
    var dark = document.documentElement.dataset.theme !== "dark";
    document.documentElement.dataset.theme = dark ? "dark" : "light"; theme.setAttribute("aria-label", dark ? "Switch to light theme" : "Switch to dark theme");
  }, "button theme-button")); theme.setAttribute("aria-label", "Switch to dark theme");
  add(actions, button("Download JSON", function () {
    var download = el("a"); download.setAttribute("href", "data:application/json;charset=utf-8," + encodeURIComponent(JSON.stringify(report, null, 2)));
    download.setAttribute("download", "elsa3-migration-report.json"); document.body.appendChild(download); download.click(); download.remove();
  }));
  add(actions, button("Print view", function () { window.print(); }, "button quiet"));
  var content = add(workspace, el("main")); content.id = "main-content";

  function renderView() {
    content.replaceChildren();
    Object.keys(navButtons).forEach(function (key) {
      if (key === activeView) navButtons[key].setAttribute("aria-current", "page"); else navButtons[key].removeAttribute("aria-current");
    });
    crumb.textContent = { overview: "Overview", workflows: "Workflows", findings: "Findings", components: "Components", run: "Run details" }[activeView];
    var head = add(content, el("div", null, "page-head")); var text = add(head, el("div"));
    add(text, el("div", report.command === "assess" ? "Migration assessment" : "Migration inventory", "eyebrow"));
    var heading = add(text, el("h1", titles[activeView][0])); heading.tabIndex = -1; add(text, el("p", titles[activeView][1]));
    add(head, badge(report.exitCode === 0 ? "No blocking findings" : "Review needed", report.exitCode === 0 ? "green" : "amber"));
    if (activeView === "overview") renderOverview();
    else if (activeView === "workflows") renderWorkflows();
    else if (activeView === "findings") renderFindings();
    else if (activeView === "components") renderComponents();
    else renderRun();
  }
  function renderOverview() {
    if (report.inputFindings.length || report.runFindings.length)
      note(content, "Some issues affect the run before individual workflows can migrate",
        plural(report.inputFindings.length, "input finding") + " and " + plural(report.runFindings.length, "shared run finding") + ". Review these alongside the workflow findings below.",
        "warning", function () { openFindings({ findingSource: report.inputFindings.length ? "input" : "run" }); }, "Review issues");
    if (report.command === "inventory" && report.components.length)
      note(content, "This inventory uses the built-in feature composition", "Run an assessment with your ported activities and functions to include them in the migration result.", "info");
    var cards = add(content, el("div", null, "stats"));
    function stat(label, value, foot, color, action) {
      var box = add(cards, button(null, action, "panel stat"));
      add(box, el("span", label, "stat-label")); add(box, el("strong", value, "stat-value " + color)); add(box, el("span", foot, "stat-foot"));
    }
    function chooseBucket(bucket) { state.workflowQuery = ""; state.workflowStatus = "all"; state.workflowBucket = bucket; navigate("workflows"); }
    stat("Definitions", summary.definitions, "Selected in this run", "", function () { chooseBucket("all"); });
    stat("Published", summary.published, "Successfully published to Elsa 4", "green", function () { state.workflowQuery = ""; state.workflowStatus = "published"; state.workflowBucket = "all"; navigate("workflows"); });
    stat("Need adjustments", summary.byBucket.convertWithAdjustments, "Source or component changes needed", "amber", function () { chooseBucket("convert-with-adjustments"); });
    stat("Incompatible", summary.byBucket.incompatible, "A redesign or decision is needed", "red", function () { chooseBucket("incompatible"); });
    var columns = add(content, el("div", null, "columns"));
    var readiness = panel(columns, "Conversion readiness", "The work needed before a definition can convert.");
    var body = add(readiness, el("div", null, "panel-body")); var total = add(body, el("div", null, "readiness-total"));
    add(total, el("strong", summary.byBucket.convertAsIs)); add(total, el("span", "of " + summary.definitions + " can convert as is", "muted"));
    var bar = add(body, el("div", null, "progress-track")); bar.setAttribute("aria-hidden", "true");
    var legend = add(body, el("div", null, "legend"));
    [["convert-as-is", summary.byBucket.convertAsIs, "green", "progress-ready"], ["convert-with-adjustments", summary.byBucket.convertWithAdjustments, "amber", "progress-adjust"], ["incompatible", summary.byBucket.incompatible, "red", "progress-incompatible"]].forEach(function (item) {
      var part = add(bar, el("span", null, item[3])); part.style.width = (summary.definitions ? item[1] / summary.definitions * 100 : 0) + "%";
      var row = add(legend, button(null, function () { chooseBucket(item[0]); }, "legend-row"));
      add(row, el("span", null, "dot " + item[2])).setAttribute("aria-hidden", "true"); add(row, el("span", bucketNames[item[0]])); add(row, el("b", item[1]));
    });
    add(add(readiness, el("div", null, "section-foot")), button(plural(summary.blockedByDependency, "workflow") + " blocked by a dependency →", function () {
      state.workflowStatus = "blocked"; state.workflowBucket = "all"; state.workflowQuery = ""; navigate("workflows");
    }, "button link"));
    var categoryPanel = panel(columns, "Findings by priority", "Counts include workflow, input and shared run findings.");
    var categoryBody = add(categoryPanel, el("div", null, "panel-body"));
    categoryOrder.forEach(function (category) {
      var row = add(categoryBody, el("div", null, "summary-row")); var text = add(row, el("div")); add(text, el("strong", categories[category]));
      add(text, el("p", { mustFix: "Resolve these to allow migration.", reconsider: "Review a change in runtime behavior.", takeIntoAccount: "Keep these details in mind." }[category]));
      var count = add(row, button(summary.byCategory[category], function () { openFindings({ findingCategory: category, showRoutine: category === "takeIntoAccount" }); }, "button badge " + tone(category)));
      count.setAttribute("aria-label", "Review " + summary.byCategory[category] + " " + categories[category] + " findings");
    });
    add(categoryPanel, el("div", plural(routineCount, "routine compatibility note") + " included in Take into account.", "section-foot"));
    var groups = new Map();
    findings.filter(function (entry) { return entry.finding.category === "mustFix"; }).forEach(function (entry) {
      var finding = entry.finding; var component = finding.componentKind ? finding.componentKind + ":" + finding.componentName : "";
      var key = finding.code + "|" + (component || finding.message);
      if (!groups.has(key)) groups.set(key, { code: finding.code, component: component, message: finding.message, count: 0, workflows: new Set() });
      var group = groups.get(key); group.count++; if (entry.definition) group.workflows.add(entry.definition.key);
    });
    var top = Array.from(groups.values()).sort(function (a, b) { return b.workflows.size - a.workflows.size || b.count - a.count || a.code.localeCompare(b.code); }).slice(0, 5);
    var issues = panel(content, "Start with shared causes", "A component or source correction can unblock several workflows."); issues.classList.add("spaced");
    if (!top.length) add(add(issues, el("div", null, "panel-body")), el("p", "No Must fix findings in this run.", "muted"));
    var list = add(issues, el("div", null, "issue-list"));
    top.forEach(function (group) {
      var row = add(list, button(null, function () {
        openFindings({ findingCode: group.code, findingComponent: group.component, findingMessage: group.component ? "" : group.message, findingCategory: "mustFix" });
      }, "issue-row"));
      add(row, el("span", "!", "issue-icon")).setAttribute("aria-hidden", "true");
      var text = add(row, el("div", null, "issue-text")); add(text, el("strong", group.message)); add(text, el("p", group.code + " · " + plural(group.count, "finding")));
      var count = add(row, el("span", null, "count-label")); add(count, el("b", group.workflows.size)); add(count, el("span", "workflows"));
    });
    add(add(issues, el("div", null, "section-foot")), button("Explore all findings →", function () { openFindings(); }, "button link"));
    add(content, el("p", plural(summary.exported, "definition") + " exported · " + plural(report.components.length, "custom component") + " identified" + (report.options.sourceTimeZone ? " · Source time zone: " + report.options.sourceTimeZone : ""), "muted small spaced"));
  }
  // Collection views follow. They render filtered results without replacing focused inputs.
  function renderWorkflows() {
    var toolbar = add(content, el("div", null, "toolbar"));
    searchBox(toolbar, "Search workflows", "Search workflow names, IDs or findings…", state.workflowQuery, function (value) { state.workflowQuery = value; draw(); });
    select(toolbar, "Conversion bucket", [["all", "All conversion buckets"], ["convert-as-is", "Convert as is"], ["convert-with-adjustments", "Needs adjustments"], ["incompatible", "Incompatible"]], state.workflowBucket, function (value) { state.workflowBucket = value; draw(); });
    select(toolbar, "Sort workflows", [["priority", "Most Must fix findings"], ["name", "Name A–Z"], ["name-desc", "Name Z–A"]], state.workflowSort, function (value) { state.workflowSort = value; draw(); });
    var bar = add(content, el("div", null, "filter-bar"));
    segments(bar, "Workflow status", [["all", "All"], ["attention", "Needs attention"], ["published", "Published"], ["blocked", "Blocked"]], state.workflowStatus, function (value) { state.workflowStatus = value; draw(); });
    add(bar, button("Clear filters", resetWorkflows, "button quiet"));
    var count = add(content, el("p", null, "result-count")); count.setAttribute("aria-live", "polite");
    var list = add(content, el("div", null, "workflow-list"));
    function draw() {
      var query = state.workflowQuery.trim().toLowerCase();
      var result = definitions.filter(function (item) {
        var d = item.data;
        return (!query || item.search.indexOf(query) >= 0) && (state.workflowBucket === "all" || d.bucket === state.workflowBucket)
          && (state.workflowStatus === "all" || (state.workflowStatus === "published" && d.published)
            || (state.workflowStatus === "blocked" && d.blockedBy.length > 0)
            || (state.workflowStatus === "attention" && (d.bucket !== "convert-as-is" || !d.published)));
      }).sort(function (a, b) {
        if (state.workflowSort === "priority") return b.counts.mustFix - a.counts.mustFix || titleName(a).localeCompare(titleName(b)) || b.data.version - a.data.version;
        return (state.workflowSort === "name-desc" ? -1 : 1) * titleName(a).localeCompare(titleName(b)) || b.data.version - a.data.version;
      });
      count.textContent = "Showing " + result.length + " of " + definitions.length + " selected definitions";
      list.replaceChildren();
      if (!result.length) {
        empty(list, definitions.length ? "No workflows match these filters" : "No workflow definitions in this run",
          definitions.length ? "Try a different name or clear the filters to return to the full collection." : "Review the input findings to see whether an export could be read.", definitions.length ? resetWorkflows : null);
        return;
      }
      result.forEach(function (item) { workflowCard(list, item); });
    }
    draw();
  }
  function workflowCard(parent, item) {
    var d = item.data; var details = add(parent, el("details", null, "workflow")); details.id = item.key;
    var heading = add(details, el("summary")); var text = add(heading, el("div"));
    add(text, el("div", titleName(item), "workflow-name"));
    var meta = add(text, el("div", null, "workflow-meta")); add(meta, el("span", "Version " + d.version));
    if (d.isReusable) add(meta, badge("Reusable activity", "purple"));
    add(meta, el("span", bucketNames[d.bucket] || d.bucket));
    var status = add(heading, el("div", null, "workflow-status"));
    add(status, badge(d.published ? "Published" : d.blockedBy.length ? "Blocked by dependency" : "Not published", d.published ? "green" : d.blockedBy.length ? "amber" : ""));
    var indicators = add(status, el("div", null, "finding-counts"));
    categoryOrder.forEach(function (category) {
      var value = item.counts[category];
      if (value) add(indicators, el("span", value + " " + categories[category].toLowerCase(), category === "mustFix" ? "error-count" : category === "reconsider" ? "warning-count" : ""));
    });
    if (!d.findings.length) add(indicators, el("span", "No findings"));
    var body = add(details, el("div", null, "workflow-body")); var populated = false;
    function populate() {
      if (populated) return; populated = true;
      var entries = [["Definition ID", el("code", d.definitionId)], ["Source version ID", el("code", d.sourceVersionId)]];
      if (d.exportedTo) entries.push(["Exported definition", el("code", d.exportedTo)]);
      if (d.wrapperExportedTo) entries.push(["Workflow wrapper", el("code", d.wrapperExportedTo)]);
      metadata(body, entries);
      if (d.blockedBy.length) {
        var dependencies = add(body, el("div", null, "dependency-box"));
        add(dependencies, el("p", "Resolve these dependencies first. This workflow will be reassessed with them."));
        d.blockedBy.forEach(function (key) { workflowLink(dependencies, key); });
      }
      categoryOrder.forEach(function (category) {
        var matches = d.findings.filter(function (finding) { return finding.category === category && !routine(finding); });
        if (!matches.length) return;
        var group = add(body, el("section", null, "finding-group")); add(group, el("h3", categories[category] + " · " + matches.length));
        var list = add(group, el("div", null, "finding-list"));
        matches.forEach(function (finding) { findingCard(list, { finding: finding, definition: item, source: "workflow" }, false); });
      });
      var notes = d.findings.filter(routine);
      if (notes.length) {
        var noteDetails = add(body, el("details", null, "routine")); add(noteDetails, el("summary", plural(notes.length, "routine compatibility note")));
        var noteList = add(noteDetails, el("div", null, "finding-list"));
        notes.forEach(function (finding) { findingCard(noteList, { finding: finding, definition: item, source: "workflow" }, false); });
      }
      if (!d.findings.some(function (finding) { return !routine(finding); }))
        add(body, el("p", d.published ? "This definition published successfully. No action is needed for the routine notes." : "No actionable findings were recorded for this definition.", "muted small spaced"));
    }
    details.addEventListener("toggle", function () {
      if (details.open) { expanded.add(item.key); populate(); } else expanded.delete(item.key);
    });
    if (expanded.has(item.key)) { populate(); details.open = true; }
  }
  function renderFindings() {
    if (state.findingCode || state.findingComponent || state.findingMessage) {
      var active = add(content, el("div", null, "active-filter"));
      add(active, el("span", "Filtered to " + (state.findingComponent || state.findingCode || "a shared cause")));
      add(active, button("Remove", function () { state.findingCode = ""; state.findingComponent = ""; state.findingMessage = ""; state.findingPage = 0; renderView(); }, "button quiet"));
    }
    var toolbar = add(content, el("div", null, "toolbar"));
    searchBox(toolbar, "Search findings", "Search messages, codes, workflows or components…", state.findingQuery, function (value) { state.findingQuery = value; state.findingPage = 0; draw(); });
    select(toolbar, "Finding source", [["all", "All sources"], ["workflow", "Workflows"], ["input", "Input files"], ["run", "Shared run"]], state.findingSource, function (value) { state.findingSource = value; state.findingPage = 0; draw(); });
    var bar = add(content, el("div", null, "filter-bar"));
    segments(bar, "Finding priority", [["all", "All"], ["mustFix", "Must fix"], ["reconsider", "Reconsider"], ["takeIntoAccount", "Take into account"]], state.findingCategory, function (value) { state.findingCategory = value; state.findingPage = 0; draw(); });
    var checkLabel = add(bar, el("label", null, "check-label")); var check = add(checkLabel, el("input"));
    check.type = "checkbox"; check.checked = state.showRoutine; add(checkLabel, el("span", "Include routine notes (" + routineCount + ")"));
    check.addEventListener("change", function () { state.showRoutine = check.checked; state.findingPage = 0; draw(); });
    var count = add(content, el("p", null, "result-count")); count.setAttribute("aria-live", "polite"); count.tabIndex = -1;
    var list = add(content, el("div", null, "finding-list")); var pagination = add(content, el("div", null, "pagination")); var pageSize = 25;
    function draw() {
      var query = state.findingQuery.trim().toLowerCase();
      var result = findings.filter(function (entry) {
        var f = entry.finding;
        return (state.showRoutine || !routine(f)) && (state.findingCategory === "all" || f.category === state.findingCategory)
          && (state.findingSource === "all" || entry.source === state.findingSource) && (!state.findingCode || f.code === state.findingCode)
          && (!state.findingComponent || f.componentKind + ":" + f.componentName === state.findingComponent)
          && (!state.findingMessage || f.message === state.findingMessage) && (!query || entry.search.indexOf(query) >= 0);
      }).sort(function (a, b) { return categoryOrder.indexOf(a.finding.category) - categoryOrder.indexOf(b.finding.category); });
      var maxPage = Math.max(0, Math.ceil(result.length / pageSize) - 1); state.findingPage = Math.min(state.findingPage, maxPage);
      var start = state.findingPage * pageSize;
      count.textContent = result.length ? "Showing " + (start + 1) + "–" + Math.min(start + pageSize, result.length) + " of " + plural(result.length, "finding") + (state.showRoutine ? "" : " · routine notes hidden") : "No matching findings";
      list.replaceChildren(); pagination.replaceChildren();
      if (!result.length) { empty(list, "No findings match these filters", "Clear the filters, change the source or include routine notes to explore the full report.", resetFindings); return; }
      result.slice(start, start + pageSize).forEach(function (entry) { findingCard(list, entry, true); });
      add(pagination, el("span", "Page " + (state.findingPage + 1) + " of " + (maxPage + 1)));
      var controls = add(pagination, el("div", null, "pagination-actions"));
      var previous = add(controls, button("← Previous", function () { state.findingPage--; draw(); count.focus(); count.scrollIntoView({ block: "start" }); })); previous.disabled = state.findingPage === 0;
      var next = add(controls, button("Next →", function () { state.findingPage++; draw(); count.focus(); count.scrollIntoView({ block: "start" }); })); next.disabled = state.findingPage === maxPage;
      add(pagination, button("Clear filters", resetFindings, "button quiet"));
    }
    draw();
  }
  function renderComponents() {
    var toolbar = add(content, el("div", null, "toolbar"));
    searchBox(toolbar, "Search components", "Search component names…", state.componentQuery, function (value) { state.componentQuery = value; draw(); });
    select(toolbar, "Component kind", [["all", "All component kinds"], ["activity", "Activities"], ["javascript-function", "JavaScript functions"], ["variable-type", "Variable types"], ["storage-driver", "Storage drivers"]], state.componentKind, function (value) { state.componentKind = value; draw(); });
    var count = add(content, el("p", null, "result-count")); count.setAttribute("aria-live", "polite");
    var list = add(content, el("div", null, "stack"));
    function reset() { state.componentQuery = ""; state.componentKind = "all"; renderView(); }
    function draw() {
      var query = state.componentQuery.trim().toLowerCase();
      var result = report.components.filter(function (component) { return (!query || component.name.toLowerCase().indexOf(query) >= 0) && (state.componentKind === "all" || component.kind === state.componentKind); });
      count.textContent = "Showing " + result.length + " of " + plural(report.components.length, "component"); list.replaceChildren();
      if (!result.length) {
        empty(list, report.components.length ? "No components match these filters" : "No custom components identified",
          report.components.length ? "Try a different name or component kind." : "This collection has no custom components listed in its inventory.", report.components.length ? reset : null);
        return;
      }
      result.forEach(function (component) {
        var box = add(list, el("article", null, "panel component")); var head = add(box, el("div", null, "component-heading"));
        add(head, el("h2", component.name, "component-name"));
        add(head, button("View findings →", function () { openFindings({ findingComponent: component.kind + ":" + component.name, showRoutine: true }); }, "button link"));
        var meta = add(box, el("div", null, "component-meta")); add(meta, badge(kindNames[component.kind] || component.kind, "purple"));
        add(meta, el("span", plural(component.definitions.length, "workflow"))); add(meta, el("span", plural(component.usages, "reference")));
        var usedBy = add(box, el("details", null, "component-workflows")); add(usedBy, el("summary", "Used by " + plural(component.definitions.length, "workflow")));
        component.definitions.forEach(function (key) { workflowLink(usedBy, key); });
      });
    }
    draw();
  }
  function renderRun() {
    var grid = add(content, el("div", null, "run-grid"));
    var run = add(grid, el("section", null, "panel")); add(run, el("h2", "Run configuration"));
    metadata(run, [
      ["Command", report.command], ["Exit code", report.exitCode + (report.exitCode === 1 ? " · findings need review" : "")],
      ["Version selection", report.options.allVersions ? "All versions" : "Latest selected versions and pinned reusable dependencies"],
      ["Elsa 3 source time zone", report.options.sourceTimeZone || "Not specified"],
      ["Local configuration", report.command === "assess" ? "Included" : "Excluded (inventory)"],
      ["Persistence", report.run.persistenceOverridden ? "Isolated in-memory database for this run" : "Host persistence was not overridden"]
    ]);
    var provenance = add(grid, el("section", null, "panel")); add(provenance, el("h2", "Report provenance"));
    metadata(provenance, [
      ["Tool", report.tool.name], ["Tool version", el("code", report.tool.version)], ["Report schema", report.schemaVersion],
      ["Content redaction", report.redacted ? "Workflow content is redacted; Elsa 4 publication messages are retained." : "Not redacted"],
      ["Exported definitions", summary.exported], ["Versions not converted", summary.notConverted]
    ]);
    if (report.missingTargets.length) {
      var missing = panel(content, "Missing dispatch targets", "These referenced workflows were not present in the export."); missing.classList.add("spaced");
      var missingBody = add(missing, el("div", null, "panel-body stack"));
      report.missingTargets.forEach(function (target) {
        var box = add(missingBody, el("div")); add(box, el("code", target.definitionId)); add(box, el("p", "Referenced by:", "muted small"));
        target.referencedBy.forEach(function (key) { workflowLink(box, key); });
      });
    }
    var versions = add(content, el("details", null, "panel run-section"));
    add(versions, el("summary", "Versions not converted (" + report.notConverted.length + ")"));
    var versionBody = add(versions, el("div", null, "section-content stack"));
    if (!report.notConverted.length) add(versionBody, el("p", "No selected versions were left out.", "muted"));
    report.notConverted.forEach(function (version) {
      var row = add(versionBody, el("div")); workflowLink(row, version.definitionId);
      metadata(row, [["Version", version.version], ["Source version ID", el("code", version.sourceVersionId)]]);
    });
    var features = add(content, el("details", null, "panel run-section")); add(features, el("summary", "Composed features (" + report.run.features.length + ")"));
    var tags = add(add(features, el("div", null, "section-content")), el("div", null, "tag-list"));
    report.run.features.forEach(function (feature) { add(tags, el("span", feature, "tag")); });
    var settings = add(content, el("details", null, "panel run-section")); add(settings, el("summary", "Setting keys (" + report.run.settingKeys.length + ")"));
    var settingBody = add(settings, el("div", null, "section-content"));
    add(settingBody, el("p", "Names only; setting values are not included in this report.", "muted small"));
    var keys = add(settingBody, el("ul", null, "key-list")); report.run.settingKeys.forEach(function (key) { add(add(keys, el("li")), el("code", key)); });
    if (!report.missingTargets.length) add(content, el("p", "No missing dispatch targets were reported.", "muted small spaced"));
  }
  window.addEventListener("hashchange", function () {
    var view = location.hash.slice(1);
    if (Object.prototype.hasOwnProperty.call(titles, view) && view !== activeView) { activeView = view; renderView(); }
  });
  renderView();
})();
