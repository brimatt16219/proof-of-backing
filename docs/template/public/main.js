// Small accessibility fixes on top of the docfx modern template. The template adds elements after loading, so changes are watched.
const fixes = [
  ["#logo", (e) => e.setAttribute("alt", "")],
  ["#autocollapse", (e) => e.setAttribute("aria-label", "Site")],
  ["#toc", (e) => e.setAttribute("aria-label", "Section")],
  ["#affix", (e) => e.setAttribute("aria-label", "On this page")],
  ["#breadcrumb", (e) => e.setAttribute("aria-label", "Breadcrumb")],
  // A panel with a name needs a role.
  ["#tocOffcanvas:not([role])", (e) => e.setAttribute("role", "region")],
  // A menu opener that is a link without an address is a button.
  ["a.dropdown-toggle:not([href])", (e) => {
    e.setAttribute("role", "button");
    e.setAttribute("tabindex", "0");
  }],
  ["a.dropdown-toggle[href='#']", (e) => e.setAttribute("role", "button")],
  // These headings label navigation, they are not part of the page's outline.
  ["#affix h5, #tocOffcanvasLabel, .next-article h5", (e) => e.setAttribute("role", "presentation")],
  // Code that scrolls sideways must be reachable with the keyboard.
  ["article pre", (e) => e.setAttribute("tabindex", "0")],
  ["article pre > code", (e) => e.scrollWidth > e.clientWidth && e.setAttribute("tabindex", "0")],
];

function apply() {
  for (const [selector, fix] of fixes) {
    for (const element of document.querySelectorAll(selector)) {
      fix(element);
    }
  }
}

export default {
  start() {
    apply();
    new MutationObserver(apply).observe(document.body, { childList: true, subtree: true });
  },
};
