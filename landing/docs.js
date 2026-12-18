(() => {
  const header = document.querySelector("header");
  const links = [...header.querySelectorAll("nav a")];
  const targets = links.map(link => document.querySelector(link.hash));
  let active;

  function updateNavigation() {
    const top = header.getBoundingClientRect().bottom + 24;
    const current = targets.findLastIndex(target => target.getBoundingClientRect().top <= top);
    if (active === links[current]) return;
    active?.removeAttribute("aria-current");
    active = links[current];
    active?.setAttribute("aria-current", "location");
  }

  for (const heading of document.querySelectorAll("section[id] > h3")) {
    const link = document.createElement("a");
    link.href = "#" + heading.parentElement.id;
    link.textContent = heading.textContent;
    heading.replaceChildren(link);
  }

  setupSearch();

  function setupSearch() {
    const search = header.querySelector(".doc-search");
    const input = search.querySelector("input");
    const panel = search.querySelector(".search-panel");
    const status = panel.querySelector('[role="status"]');
    const list = panel.querySelector('[role="listbox"]');
    // Index the rendered guide before adding the Copy controls.
    const chapters = [...document.querySelectorAll("article section")].map(section => {
      const title = section.querySelector("h3").textContent;
      const part = section.closest("article").querySelector("h2").textContent;
      const text = section.innerText.replace(/\s+/g, " ").slice(title.length).trim();
      return { id: section.id, title, part, text, body: text.toLowerCase(), heading: title.toLowerCase() };
    });
    let selected = -1;

    function close() {
      panel.hidden = true;
      input.setAttribute("aria-expanded", "false");
      input.removeAttribute("aria-activedescendant");
      selected = -1;
    }

    function select(index) {
      list.children[selected]?.setAttribute("aria-selected", "false");
      selected = index;
      const option = list.children[index];
      option.setAttribute("aria-selected", "true");
      input.setAttribute("aria-activedescendant", option.id);
      if (index === 0) panel.scrollTop = 0;
      else option.scrollIntoView({ block: "nearest" });
    }

    function render() {
      const query = input.value.toLowerCase().trim().replace(/\s+/g, " ");
      close();
      list.replaceChildren();
      if (!query) return;

      const terms = query.split(" ");
      const matches = [];
      for (const chapter of chapters) {
        const { heading, body } = chapter;
        if (!terms.every(term => heading.includes(term) || body.includes(term))) continue;
        const score = heading.includes(query) ? 3 : body.includes(query) ? 2 :
          terms.some(term => heading.includes(term)) ? 1 : 0;
        matches.push({ chapter, score });
      }
      matches.sort((a, b) => b.score - a.score);
      for (const { chapter } of matches) {
        const { id, title, part, text, body } = chapter;
        const option = document.createElement("a");
        option.id = "result-" + id;
        option.href = "#" + id;
        option.tabIndex = -1;
        option.setAttribute("role", "option");
        option.setAttribute("aria-selected", "false");
        const label = document.createElement("strong");
        label.textContent = part + " / " + title;
        option.append(label);

        const term = body.includes(query) ? query : terms.find(word => body.includes(word));
        if (term) {
          const at = body.indexOf(term);
          const start = at < 65 ? 0 : text.lastIndexOf(" ", at - 35) + 1;
          const cut = text.indexOf(" ", Math.max(start + 115, at + term.length));
          const end = cut === -1 ? text.length : cut;
          const mark = document.createElement("mark");
          mark.textContent = text.slice(at, at + term.length);
          option.append(start ? "…" : "", text.slice(start, at), mark,
            text.slice(at + term.length, end), end < text.length ? "…" : "");
        } else {
          option.append(text.slice(0, 125) + (text.length > 125 ? "…" : ""));
        }
        list.append(option);
      }
      panel.hidden = false;
      input.setAttribute("aria-expanded", "true");
      status.textContent = matches.length
        ? matches.length + (matches.length === 1 ? " chapter" : " chapters")
        : "No matching chapters. Try a different keyword.";
      if (matches.length) select(0);
    }

    input.addEventListener("input", render);
    input.addEventListener("focus", render);
    input.addEventListener("keydown", event => {
      if (event.isComposing) return;
      if (event.key === "Escape") {
        event.preventDefault();
        input.value = "";
        input.blur();
        close();
      } else if (event.key === "Enter" && selected >= 0) {
        event.preventDefault();
        list.children[selected].click();
      } else if (list.childElementCount && ["ArrowUp", "ArrowDown"].includes(event.key)) {
        event.preventDefault();
        const count = list.childElementCount;
        select((selected + (event.key === "ArrowDown" ? 1 : -1) + count) % count);
      }
    });
    list.addEventListener("mousedown", event => event.preventDefault());
    list.addEventListener("click", event => {
      if (!event.target.closest("a")) return;
      input.blur();
      close();
    });
    search.addEventListener("focusout", event => {
      if (!search.contains(event.relatedTarget)) close();
    });
    search.hidden = false;
  }

  for (const block of document.querySelectorAll("pre")) {
    const wrapper = document.createElement("div");
    wrapper.className = "snippet";
    const button = document.createElement("button");
    button.type = "button";
    button.textContent = "Copy";
    button.setAttribute("aria-live", "polite");
    block.replaceWith(wrapper);
    wrapper.append(block, button);

    let reset;
    button.addEventListener("click", async () => {
      try {
        await navigator.clipboard.writeText(block.textContent);
        button.textContent = "Copied";
      } catch {
        const range = document.createRange();
        range.selectNodeContents(block);
        const selection = window.getSelection();
        selection.removeAllRanges();
        selection.addRange(range);
        button.textContent = "Selected";
      }
      clearTimeout(reset);
      reset = setTimeout(() => { button.textContent = "Copy"; }, 2200);
    });
  }

  updateNavigation();
  window.addEventListener("scroll", updateNavigation, { passive: true });
  window.addEventListener("resize", updateNavigation);
})();
