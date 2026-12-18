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
