// GitHub: pull request and Actions pages turn their tab icon yellow / green / red with the checks.
// When it changes from "running" to passed or failed, NotchBar is told.
(() => {
  let state = null, observer = null;

  function read() {
    const link = document.querySelector('link[rel~="icon"].js-site-favicon, link[rel~="icon"]');
    const href = link ? link.getAttribute("href") || "" : "";
    if (/favicon-pending/.test(href)) return "pending";
    if (/favicon-success/.test(href)) return "success";
    if (/favicon-failure/.test(href)) return "failure";
    return null;
  }

  function check() {
    const now = read();
    if (state === "pending" && (now === "success" || now === "failure")) {
      const repo = location.pathname.split("/")[2] || "";
      NB.send({ t: "ci", state: now, repo });
    }
    state = now;
  }

  NB.watch(() => {
    if (NB.on("gh") && !observer) {
      observer = new MutationObserver(check);
      observer.observe(document.head, { subtree: true, childList: true, attributes: true, attributeFilter: ["href"] });
      state = read();
    } else if (!NB.on("gh") && observer) {
      observer.disconnect();
      observer = null;
    }
  });
})();
