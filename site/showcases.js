const player = document.querySelector("#player");
const title = document.querySelector("#player-title");
const status = document.querySelector("#player-status");
const view = document.querySelector("#player-view");
const standalone = document.querySelector("#player-standalone");
let launch = 0;
let runtimeStatus;

async function openDemo(link) {
  const request = ++launch;
  const name = link.dataset.demo;
  title.textContent = name;
  standalone.href = link.href;
  status.hidden = false;
  status.textContent = "Checking WebGPU support…";

  const poster = new Image(1080, 608);
  poster.alt = "Frame captured in this Vultured demo";
  poster.src = link.dataset.poster;
  view.replaceChildren(poster);
  player.showModal();

  let adapter;
  try {
    adapter = window.isSecureContext ? await navigator.gpu?.requestAdapter() : null;
  } catch {
    // Keep the poster visible when the browser could not provide an adapter.
  }
  if (request !== launch || !player.open) return;
  if (!adapter) {
    status.textContent = "WebGPU is unavailable here. You can still view the captured frame.";
    return;
  }

  const frame = document.createElement("iframe");
  frame.title = name;
  frame.src = link.href;
  frame.addEventListener("load", () => {
    if (request !== launch || !player.open) return;
    const state = frame.contentDocument?.querySelector("[role=status]");
    function syncStatus() {
      if (request !== launch || !player.open) return;
      if (state?.dataset.state === "running") {
        status.hidden = true;
      } else if (!state || state.dataset.state === "error") {
        runtimeStatus?.disconnect();
        runtimeStatus = undefined;
        status.hidden = false;
        status.textContent = "The player could not start here. You can still view the captured frame.";
        view.replaceChildren(poster);
      }
    }
    if (state) {
      runtimeStatus = new MutationObserver(syncStatus);
      runtimeStatus.observe(state, { attributes: true, attributeFilter: ["data-state"] });
    }
    syncStatus();
  }, { once: true });
  status.textContent = "Loading the Vultured player…";
  view.replaceChildren(frame);
}

for (const link of document.querySelectorAll("a[data-demo]")) {
  link.addEventListener("click", event => {
    if (typeof player.showModal !== "function" || event.button || event.ctrlKey ||
      event.metaKey || event.shiftKey || event.altKey) return;
    event.preventDefault();
    void openDemo(link);
  });
}

player.addEventListener("close", () => {
  launch++;
  runtimeStatus?.disconnect();
  runtimeStatus = undefined;
  view.replaceChildren();
});
