"use strict";

const get = (id) => document.getElementById(id);
const token = document.querySelector('meta[name="panel-token"]').content;
const statuses = {
  running: "运行中", stopped: "已停止", starting: "启动中", stopping: "停止中",
  unknown: "无法检测", unavailable: "网页未就绪",
};
const iconPaths = {
  magpie: '<rect x="3" y="4" width="18" height="16" rx="2"/><path d="M3 9h18m-12 4-2 2 2 2m6-4 2 2-2 2"/>',
  sniplite: '<path d="M11 7h4m-4 10h4M6 11v2m12-2v2M8 3H5a2 2 0 0 0-2 2v3m13-5h3a2 2 0 0 1 2 2v3M8 21H5a2 2 0 0 1-2-2v-3m13 5h3a2 2 0 0 0 2-2v-3"/>',
  battery: '<rect x="2.5" y="7" width="17" height="10" rx="2"/><path d="M22 10v4m-10-4-2 2h3l-2 2"/>',
  website: '<rect x="4" y="4" width="6" height="6" rx="1"/><rect x="14" y="4" width="6" height="6" rx="1"/><rect x="4" y="14" width="6" height="6" rx="1"/><rect x="14" y="14" width="6" height="6" rx="1"/>',
  app: '<rect x="3" y="4" width="18" height="16" rx="2"/><path d="M3 9h18"/>',
  edit: '<path d="m15 5 4 4M5 19l4-.8L19.5 7.7a1.4 1.4 0 0 0 0-2l-1.2-1.2a1.4 1.4 0 0 0-2 0L5.8 15z"/>',
  start: '<path d="M8 5.5a.8.8 0 0 1 1.2-.7l10 6.5a.8.8 0 0 1 0 1.4l-10 6.5a.8.8 0 0 1-1.2-.7z" fill="currentColor" stroke="none"/>',
  stop: '<rect x="6" y="6" width="12" height="12" rx="1.5" fill="currentColor" stroke="none"/>',
};
const icon = (kind, size) => `<svg width="${size}" height="${size}" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${iconPaths[kind] ?? iconPaths.app}</svg>`;
const services = new Map();
let connected = false;
let reading = false;
let writing = false;
let generation = 0;
let editing = null;
let confirmation = null;
let connectionError = false;

const element = (tag, css, value) => {
  const item = document.createElement(tag);
  item.className = css;
  if (value !== undefined) item.textContent = value;
  return item;
};

function message(target, text = "", tone = "error") {
  target.hidden = !text;
  target.textContent = text;
  target.classList.toggle("feedback-note", tone === "note");
}

function updateHeaderActions() {
  get("add").disabled = !connected || writing;
  get("start-all").disabled = !connected || writing || ![...services.values()].some((service) => service.status === "stopped");
}

function setConnection(online) {
  connected = online;
  get("connection").className = `connection caption-3 ${online ? "live" : "offline"}`;
  get("connection").lastElementChild.textContent = online ? "本机已连接" : "本机连接中断";
  updateHeaderActions();
}

async function api(path = "", method = "GET", body) {
  const response = await fetch(`/api/services${path}`, {
    method, body: JSON.stringify(body),
    headers: { "X-Panel-Token": token, ...(body ? { "Content-Type": "application/json" } : {}) },
    signal: AbortSignal.timeout(12000),
  });
  if (!response.ok) {
    const failure = await response.json().catch(() => null);
    throw new Error(failure?.message ?? "本机面板暂未响应，请稍后重试。");
  }
  if (response.status === 204) return;
  return response.json();
}

function makeCard({ entry, status, count, detail, canOpen, canForce }) {
  const busy = status === "starting" || status === "stopping";
  const card = element("article", "card");
  card.dataset.id = entry.id;
  card.setAttribute("aria-labelledby", `name-${entry.id}`);

  function button(action, label, css, disabled = false) {
    const item = element("button", css);
    item.type = "button";
    item.dataset.action = action;
    item.disabled = disabled;
    if (action === "open" || action === "force") item.textContent = label;
    else {
      item.title = label;
      item.setAttribute("aria-label", label);
    }
    if (iconPaths[action]) item.innerHTML = icon(action, 18);
    return item;
  }

  const top = element("h3", "card-top");
  const folder = button("folder", `打开 ${entry.name} 的启动文件夹`, "service-folder");
  const kind = Object.hasOwn(iconPaths, entry.kind) ? entry.kind : "app";
  const graphic = element("span", `app-icon ${kind}`);
  graphic.innerHTML = icon(kind, 18);
  const name = element("span", "service-name", entry.name);
  name.id = `name-${entry.id}`;
  folder.append(graphic, name);
  top.append(folder);

  const badge = element("span", `status caption-3 ${status}`);
  badge.append(element("span", `dot ${status}`), statuses[status], count > 1 ? ` · ${count} 个实例` : "");
  const actions = element("div", "card-actions");
  if (entry.kind === "magpie" && canOpen) actions.append(button("open", "打开网页", "button button-sm outline"));
  if (canForce) actions.append(button("force", "强制结束", "button button-sm text-danger"));
  const action = status === "stopping" || (count > 0 && status !== "starting") ? "stop" : "start";
  const label = busy ? statuses[status] : action === "start" ? "启动" : "关闭";
  const css = "button button-sm icon-button";
  actions.append(button(action, `${label} ${entry.name}`, status === "stopped" ? css + " primary" : css, busy || status === "unknown"));
  card.append(top, badge, actions, button("edit", `编辑 ${entry.name}`, css, busy));
  if (detail) card.append(element("p", "body-6 card-detail", detail));
  return card;
}

function apply(panel) {
  const list = panel.services;
  const container = get("cards");
  const previous = new Map(services);
  if (!previous.size) container.replaceChildren();
  services.clear();
  for (const service of list) {
    const { id } = service.entry;
    const existing = previous.get(id);
    previous.delete(id);
    const state = JSON.stringify(service);
    if (existing?.state === state) {
      services.set(id, existing);
      continue;
    }
    const node = makeCard(service);
    services.set(id, { ...service, state, node });
    if (!existing) container.append(node);
    else {
      const focused = existing.node.contains(document.activeElement) && document.activeElement.dataset.action;
      existing.node.replaceWith(node);
      if (focused) node.querySelector(`button[data-action="${focused}"]:not(:disabled)`)?.focus({ preventScroll: true });
    }
  }
  for (const { node } of previous.values()) node.remove();
  if (list.length === 0) {
    const empty = element("div", "empty");
    empty.append(element("h3", "title-3", "暂无服务"), element("p", "body-6", "点击「添加服务」，将本机程序添加到面板。"));
    get("cards").replaceChildren(empty);
  }
  for (const [id, predicate] of [
    ["running", (item) => item.status === "running"], ["stopped", (item) => item.status === "stopped"],
    ["changing", (item) => ["starting", "stopping"].includes(item.status)],
    ["check", (item) => !!item.detail || ["unknown", "unavailable"].includes(item.status)],
  ]) get(id).textContent = list.filter(predicate).length;
  get("total").textContent = list.length;
  get("cards").setAttribute("aria-busy", "false");
  get("checked-at").textContent = `更新于 ${new Date(panel.checkedAt).toLocaleTimeString("zh-CN", { hour12: false })}`;
  setConnection(true);
}

async function refresh() {
  if (reading || writing) return;
  reading = true;
  const version = generation;
  try {
    const panel = await api();
    if (generation !== version) return;
    apply(panel);
    if (connectionError) message(get("feedback"));
    connectionError = false;
  } catch (error) {
    if (generation !== version) return;
    setConnection(false);
    connectionError = true;
    message(get("feedback"), error instanceof TypeError ? "无法连接本机后台，重新打开启动台后可重试。" : error.message);
  } finally { reading = false; }
}

async function runWrite(errorBox, operation) {
  if (writing || !connected) return false;
  writing = true;
  generation += 1;
  message(errorBox);
  get("save").disabled = true;
  get("confirm").disabled = true;
  updateHeaderActions();
  try {
    await operation();
    return true;
  } catch (error) {
    message(errorBox, error.message);
    return false;
  } finally {
    writing = false;
    get("save").disabled = false;
    get("confirm").disabled = false;
    updateHeaderActions();
  }
}

function write(path, method, body, errorBox) {
  return runWrite(errorBox, async () => {
    apply(await api(path, method, body));
  });
}

function startAll() {
  const entries = [...services.values()].filter((service) => service.status === "stopped").map((service) => service.entry);
  if (!entries.length) return;

  const feedback = get("feedback");
  void runWrite(feedback, async () => {
    message(feedback, `正在发送 ${entries.length} 项启动请求…`, "note");
    const failures = [];
    let sent = 0;
    for (const { id, name } of entries) {
      if (services.get(id)?.status !== "stopped") continue;
      try {
        apply(await api(`/${id}/action`, "POST", { action: "start" }));
        sent += 1;
      } catch (error) {
        failures.push(`${name}启动失败。${error.message}`);
      }
    }

    const result = [];
    if (sent) result.push(`已发送 ${sent} 项启动请求。`);
    result.push(...failures);
    message(feedback, result.join(" ") || "当前没有需要启动的服务。", failures.length ? "error" : "note");
  });
}

function openEntry(service) {
  editing = service?.entry.id ?? null;
  const form = get("entry-form");
  form.reset();
  form.querySelector("details").open = false;
  for (const field of ["name", "path", "arguments", "workingDirectory", "monitorPath"]) {
    form.elements[field].value = service?.entry[field] ?? "";
  }
  get("entry-title").textContent = editing ? "编辑服务" : "添加服务";
  get("remove").hidden = !editing;
  message(get("form-error"));
  get("entry-dialog").showModal();
}

function ask(title, description, label, action) {
  get("confirm-title").textContent = title;
  get("confirm-text").textContent = description;
  get("confirm").textContent = label;
  message(get("confirm-error"));
  confirmation = action;
  get("confirm-dialog").showModal();
}

get("cards").addEventListener("click", (event) => {
  const card = event.target.closest(".card");
  const button = event.target.closest("button[data-action]");
  if (!card || button?.disabled || !connected || writing) return;
  const { id } = card.dataset;
  const action = button?.dataset.action ?? "folder";
  const service = services.get(id);
  if (!service) return;
  if (action === "folder") {
    if (!button && window.getSelection()?.isCollapsed === false) return;
    void runWrite(get("feedback"), () => api(`/${id}/folder`, "POST"));
    return;
  }
  if (action === "edit") { openEntry(service); return; }
  const request = (errorBox, confirmation) => write(`/${id}/action`, "POST", { action, confirmation }, errorBox);
  if (action === "force") {
    ask(`强制结束 ${service.entry.name}`, "程序可能有尚未保存的内容。要强制结束上次未退出的实例吗？", "强制结束",
      () => request(get("confirm-error"), service.revision));
  } else if (action === "stop" && service.count > 1) {
    ask(`关闭 ${service.entry.name}`, `将尝试正常关闭当前的 ${service.count} 个实例。`, "关闭全部实例",
      () => request(get("confirm-error"), service.revision));
  } else void request(get("feedback"));
});

get("start-all").addEventListener("click", startAll);
get("add").addEventListener("click", () => openEntry());
get("reload").addEventListener("click", refresh);
get("entry-form").addEventListener("submit", async (event) => {
  event.preventDefault();
  const body = Object.fromEntries(new FormData(event.currentTarget));
  const ok = await write(editing ? `/${editing}` : "", editing ? "PUT" : "POST", body, get("form-error"));
  if (ok) get("entry-dialog").close();
});
get("remove").addEventListener("click", () => {
  const id = editing;
  const name = services.get(id)?.entry.name;
  if (!name) return;
  ask(`移除 ${name}`, "此操作会删除面板里的条目配置。", "移除条目", async () => {
    const ok = await write(`/${id}`, "DELETE", undefined, get("confirm-error"));
    if (ok) get("entry-dialog").close();
    return ok;
  });
});
get("confirm").addEventListener("click", async () => {
  if (await confirmation?.()) get("confirm-dialog").close();
});
for (const button of document.querySelectorAll("[data-close]")) {
  button.addEventListener("click", () => { if (!writing) get(button.dataset.close).close(); });
}
for (const dialog of document.querySelectorAll("dialog")) {
  dialog.addEventListener("cancel", (event) => { if (writing) event.preventDefault(); });
}

void refresh();
window.setInterval(refresh, 2000);
