(() => {
"use strict";
const host = document.getElementById("desktopPreview");
const root = host.attachShadow({mode:"open"});
const $ = id => root.getElementById(id);
let observer;
let updateLocation;
function send(action) {
  post({type:"previewAction", action});
  if (action !== "cancel" && action !== "apply") return;
  observer?.disconnect();
  updateLocation = null;
  root.replaceChildren();
  host.hidden = true;
  document.getElementById("settings").inert = false;
  document.getElementById("previewArrange").focus();
}
const make = (tag, cls, text) => {
  const el = document.createElement(tag);
  if (cls) el.className = cls;
  if (text != null) el.textContent = text;
  return el;
};
const same = (a,b) => a && b && a.left === b.left && a.top === b.top && a.width === b.width && a.height === b.height;
const dimensions = r => r.width + " × " + r.height;
const where = (r,s) => {
  if (same(r,s)) return "Full work area";
  const x = (r.left + r.width / 2 - s.left) / s.width;
  const y = (r.top + r.height / 2 - s.top) / s.height;
  const col = x < .49 ? "left" : x > .51 ? "right" : "";
  const row = y < .49 ? "top" : y > .51 ? "bottom" : "";
  const label = [row,col].filter(Boolean).join(" ") || "center";
  return label[0].toUpperCase() + label.slice(1);
};

function render(windows, screens) {
  const count = windows.filter(w => w.target).length;
  let selected = 0, after = true;
  const rows = [], zones = [], tiles = [];
  const monitor = w => screens.find(d => same(d.work,w.screen));
  const display = w => "Display " + (monitor(w)?.number ?? "?");
  let activeScreen = windows.length && monitor(windows[0]) || screens.find(d => d.here) || screens[0];
  const minX = Math.min(...screens.map(d => d.bounds.left));
  const minY = Math.min(...screens.map(d => d.bounds.top));
  const width = Math.max(...screens.map(d => d.bounds.left+d.bounds.width)) - minX;
  const height = Math.max(...screens.map(d => d.bounds.top+d.bounds.height)) - minY;
  function choose(d) {
    activeScreen = d;
    selected = windows.findIndex(w => monitor(w) === d);
    update();
    rows[selected]?.scrollIntoView({block:"nearest"});
  }
  screens.forEach((d,i) => {
    const label = "Display " + d.number + (d.primary ? " · Primary" : "");
    const tile = make("button","tile",d.number);
    tile.title = label+" · "+dimensions(d.bounds);
    tile.setAttribute("aria-label",tile.title);
    tile.onclick = () => choose(d);
    tiles.push(tile);
    $("topology").append(tile);
    $("pick").append(new Option(label, i));
  });
  $("pick").onchange = () => choose(screens[$("pick").selectedIndex]);
  $("identify").onclick = () => send("identify");
  $("screens").hidden = screens.length === 1;
  const title = w => w.title || w.app || "Window";
  const size = () => {
    const ratio = Math.min($("topology").clientWidth/width, $("topology").clientHeight/height);
    tiles.forEach((tile,i) => {
      const b = screens[i].bounds;
      Object.assign(tile.style,{
        left:((b.left-minX)*ratio+($("topology").clientWidth-width*ratio)/2)+"px",
        top:((b.top-minY)*ratio+($("topology").clientHeight-height*ratio)/2)+"px",
        width:b.width*ratio+"px",height:b.height*ratio+"px"
      });
    });
    const s = activeScreen.work;
    const scale = Math.min($("stage").clientWidth / s.width, $("stage").clientHeight / s.height);
    $("map").style.width = s.width * scale + "px";
    $("map").style.height = s.height * scale + "px";
  };
  function update() {
    const w = windows[selected], s = activeScreen.work;
    const local = windows.filter(v => monitor(v) === activeScreen);
    $("pick").selectedIndex = screens.indexOf(activeScreen);
    tiles.forEach((tile,i) => tile.setAttribute("aria-pressed",screens[i] === activeScreen));
    $("screenInfo").textContent = dimensions(activeScreen.bounds)+" px"+(activeScreen.here ? " · Settings on this screen" : "");
    $("display").textContent = screens.length === 1 ? "Display " + activeScreen.number + " · Primary" :
      local.length + (local.length === 1 ? " window" : " windows") + " on display " + activeScreen.number;
    $("resolution").textContent = dimensions(s) + " px · Work area";
    $("vacant").hidden = !!w;
    $("inspect").hidden = !w;
    if (w) {
    $("name").textContent = $("name").title = title(w);
    $("size").textContent = dimensions(w.current) + (w.target ? " → " + dimensions(w.target) + " px" : " px · Stays in place");
    $("inspect").title = after && w.target ? "Show the planned position on your desktop" : "Show the current position";

    const shared = windows.filter(v => same(v.target,w.target) && same(v.screen,s)).length;
    $("hint").textContent = !w.target ? w.reason + ". This window stays where it is." :
      shared > 1 ? shared + " windows share this spot. Select each one in the list." :
      w.custom ? "If a window cannot fit, it may fill the work area." :
      !after ? "These are the current positions. Nothing has moved." :
      "Select a window to inspect its position.";
    } else {
      $("name").textContent = "Nothing to arrange here";
      $("size").textContent = "Select another display or go back to Settings.";
      $("hint").textContent = count ? "Arrange applies to all displays." : "Open or restore a window to try again.";
    }
    $("before").setAttribute("aria-pressed", !after);
    $("after").setAttribute("aria-pressed", after);
    size();
    windows.forEach((v,i) => {
      const zone = zones[i], active = i === selected;
      rows[i].setAttribute("aria-pressed", active);
      zone.hidden = !same(v.screen,s) || (!v.target && !active);
      if (zone.hidden) return;
      const r = after && v.target || v.current;
      const anchor = (offset,length,total) => {
        const center = (offset + length/2)/total;
        return center < .49 ? "start" : center > .51 ? "end" : "center";
      };
      zone.style.placeItems = anchor(r.top-s.top,r.height,s.height)+" "+anchor(r.left-s.left,r.width,s.width);
      zone.classList.toggle("selected",active);
      zone.setAttribute("aria-pressed",active);
      Object.assign(zone.style,{
        left:(r.left-s.left)/s.width*100+"%",top:(r.top-s.top)/s.height*100+"%",
        width:r.width/s.width*100+"%",height:r.height/s.height*100+"%"
      });
    });
  }

  $("summary").textContent = count ? count + (count === 1 ? " window" : " windows") +
    " to arrange · " + (windows.length-count) + " staying in place" : "No windows will move.";
  $("apply").hidden = !count;
  $("apply").firstChild.textContent = "Arrange " + count + (count === 1 ? " window " : " windows ");
  $("back").onclick = () => send("cancel");
  $("cancel").onclick = () => send("cancel");
  $("apply").onclick = () => { if (count) send("apply"); };
  $("inspect").onclick = () => send((after ? "inspect:" : "current:") + selected);
  $("before").onclick = () => { after = false; update(); };
  $("after").onclick = () => { after = true; update(); };
  root.querySelector(".preview").addEventListener("keydown", e => {
    if (e.repeat) return;
    if (e.key === "Escape") send("cancel");
    if (e.key === "Enter" && e.target.classList.contains("preview") && count) send("apply");
  });
  root.querySelector(".switch").hidden = !count;
  updateLocation = number => {
    for (const screen of screens) screen.here = screen.number === number;
    update();
  };
  if (!windows.length) $("list").append(make("h2","","Open or restore an app to preview its position."));
  if (screens.length > 1) {
    $("summary").textContent = screens.length + " displays · " + $("summary").textContent;
    if (count) $("apply").firstChild.textContent = "Arrange all (" + count + ") ";
  }
  windows.forEach((w,i) => {
    if (i === 0 || i === count) {
      const heading = make("h2", "", w.target ? "To arrange" : "Staying in place");
      heading.append(make("span","",w.target ? count : windows.length-count));
      $("list").append(heading);
    }
    const row = make("button","row");
    const pos = w.target ? where(w.target,w.screen) : w.reason;
    const caption = (screens.length > 1 ? display(w) + " · " : "") + pos;
    row.title = title(w) + " · " + caption;
    const label = make("div");
    label.append(make("strong","",title(w)),make("small","",caption));
    const icon = make("span","initial",(w.app || title(w))[0].toUpperCase());
    if (w.icon) {
      const img = make("img");
      img.alt = "";
      img.src = w.icon;
      img.onerror = () => img.replaceWith(icon);
      row.append(img);
    } else row.append(icon);
    const marker = String.fromCharCode(65 + i%26) + (i >= 26 ? Math.floor(i/26)+1 : "");
    row.append(label,make("span","num",marker));
    const zone = make("button","zone" + (w.target ? "" : " stay"));
    zone.tabIndex = -1;
    zone.title = row.title;
    zone.setAttribute("aria-label",row.title);
    const chip = make("span","chip");
    chip.append(make("b","num",marker),make("span","",w.app || title(w)));
    zone.append(chip);
    row.onclick = zone.onclick = () => {
      selected = i;
      activeScreen = monitor(w) || activeScreen;
      update();
      row.scrollIntoView({block:"nearest"});
    };
    rows.push(row);
    zones.push(zone);
    $("list").append(row);
    $("map").append(zone);
  });
  observer = new ResizeObserver(size);
  observer.observe($("stage"));
  observer.observe($("topology"));
  update();
  root.querySelector(".preview").focus();
}


window.chrome?.webview?.addEventListener("message", ({data}) => {
  if (data?.type === "previewLocation") updateLocation?.(data.here);
  if (data?.type === "previewUnavailable") {
    document.getElementById("layoutNote").textContent = "Preview unavailable. Resume PeekDows or retry in a moment.";
    return;
  }
  if (data?.type !== "desktopPreview") return;
  try {
    document.getElementById("layoutNote").textContent = "";
    root.replaceChildren(document.getElementById("previewContent").content.cloneNode(true));
    document.getElementById("settings").inert = true;
    host.hidden = false;
    render(data.windows, data.displays);
  } catch (error) {
    send("cancel");
    document.getElementById("layoutNote").textContent = "Could not display this layout. Try again.";
    console.error(error);
  }
});
})();
