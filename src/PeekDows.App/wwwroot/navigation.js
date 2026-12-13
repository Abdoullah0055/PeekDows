"use strict";

// Search only the settings vocabulary, never process names or window titles.
const search = $("find");
const sections = [...document.querySelectorAll("nav [data-page]")].map(button => {
  const name = button.dataset.page;
  const panel = $("page-" + name);
  const labels = [...panel.querySelectorAll("h1,h2,.t,.d,summary,label,.choice-name,.capture")];
  const aliases = {
    layout: "zones monitors split size rangement écran disposition grille",
    general: "auto pause activation démarrage notifications animation",
    sound: "audio chime mp3 wav son durée",
    windows: "pins grid rules épingler fenêtres",
    ignored: "exceptions applications exclusions ignorer",
    hotkeys: "keyboard shortcuts raccourcis clavier",
    focus: "threshold mouse souris geste seuil",
    about: "logs folder journaux dossier version"
  };
  return {button, panel, name, text: normalize([button.textContent, aliases[name], ...labels.map(x => x.textContent)].join(" "))};
});

function normalize(text) {
  return text.normalize("NFD").replace(/\p{Diacritic}/gu, "").toLowerCase().trim();
}

function filterSections() {
  const words = normalize(search.value).split(/\s+/);
  for (const {button, text} of sections) button.hidden = !words.every(word => text.includes(word));
  for (const group of document.querySelectorAll(".group")) group.hidden = !!search.value;
  $("noMatch").hidden = sections.some(x => !x.button.hidden);
}

for (const item of sections) {
  item.button.addEventListener("click", () => {
    stopHotkeyCapture();
    search.value = "";
    filterSections();
    for (const { button, panel } of sections) {
      const active = item.panel === panel;
      button.classList.toggle("active", active);
      panel.classList.toggle("active", active);
      if (active) button.setAttribute("aria-current", "page");
      else button.removeAttribute("aria-current");
    }
    $("main").scrollTop = 0;
    item.button.scrollIntoView({ block: "nearest", inline: "nearest" });
    if (item.name === "windows" || item.name === "ignored") requestWindows();
    if (item.name === "guide" && guideStep !== null && !$("guideLesson").hidden)
      showGuideLesson(guideStep);
  });
}

search.addEventListener("input", filterSections);
search.addEventListener("keydown", event => {
  if (event.key === "Escape") {
    search.value = "";
    filterSections();
  }
  if (event.key === "Enter" || event.key === "ArrowDown") {
    event.preventDefault();
    const first = sections.find(x => !x.button.hidden);
    if (event.key === "ArrowDown") first?.button.focus();
    else if (first) {
      first.button.click();
      first.panel.querySelector("h1").focus();
    }
  }
});

document.addEventListener("keydown", event => {
  if ($("settings").inert) return;
  if (event.defaultPrevented || event.isComposing || pendingUnignore || hotkeyCapture ||
      !event.ctrlKey || event.altKey || event.shiftKey || event.metaKey) return;
  if (event.key.toLowerCase() === "k") {
    event.preventDefault();
    search.focus();
    search.select();
  } else if (event.key.toLowerCase() === "s") {
    event.preventDefault();
    $("saveBtn").click();
  }
});
