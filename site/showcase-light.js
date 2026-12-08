const toggle = document.querySelector("#toggle-light");
const canvas = document.querySelector("canvas");
const status = document.querySelector("[role=status]");

function sync() {
  toggle.disabled = status.dataset.state !== "running";
}

toggle.addEventListener("click", () => {
  for (const type of ["keydown", "keyup"]) {
    canvas.dispatchEvent(new KeyboardEvent(type, { code: "KeyL", key: "l", cancelable: true }));
  }
});

new MutationObserver(sync).observe(status, { attributes: true, attributeFilter: ["data-state"] });
sync();
