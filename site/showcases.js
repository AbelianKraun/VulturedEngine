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

// The hero runs the logo demo live over its captured frame. The frame fades in once the player is running and stays
// as the picture when WebGPU is missing or the player fails. The demo only sways, so the view takes no input.
async function startHero() {
  const view = document.querySelector(".hero-view[data-live]");
  if (!view) return;
  let adapter;
  try {
    adapter = window.isSecureContext ? await navigator.gpu?.requestAdapter() : null;
  } catch {
    return;
  }
  if (!adapter) return;
  const frame = document.createElement("iframe");
  frame.title = "Vultured in 3D, running live";
  frame.tabIndex = -1;
  frame.setAttribute("aria-hidden", "true");
  frame.src = view.dataset.live;
  frame.addEventListener("load", () => {
    const state = frame.contentDocument?.querySelector("[role=status]");
    if (!state) return frame.remove();
    const sync = () => {
      if (state.dataset.state === "running") {
        view.classList.add("live");
        view.closest("figure").querySelector("figcaption").textContent = "Running live in the Vultured WebGPU player";
        observer.disconnect();
      } else if (state.dataset.state === "error") {
        observer.disconnect();
        frame.remove();
      }
    };
    const observer = new MutationObserver(sync);
    observer.observe(state, { attributes: true, attributeFilter: ["data-state"] });
    sync();
  }, { once: true });
  view.append(frame);
}

void startHero();
