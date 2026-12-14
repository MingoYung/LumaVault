(() => {
  const paths = {
    vault: '<rect x="3" y="4" width="18" height="16" rx="4"/><circle cx="13.5" cy="12" r="3.2"/><path d="M6 8v3m0 3v2m7.5-7v2m2.5 1h-2"/>',
    star: '<path d="m12 3 2.8 5.7 6.3.9-4.5 4.4 1 6.3-5.6-3-5.6 3 1-6.3-4.5-4.4 6.3-.9z"/>',
    bot: '<rect x="3" y="7" width="18" height="13" rx="4"/><path d="M12 3v4m-5 5v2m10-2v2m-7 3h4"/>',
    laptop: '<rect x="4.5" y="4.5" width="15" height="12" rx="2"/><path d="M2 19h20"/>',
    panels: '<rect x="3" y="4" width="18" height="16" rx="3"/><path d="M9 5v14"/>',
    search: '<circle cx="10.5" cy="10.5" r="6.5"/><path d="m16 16 4.5 4.5"/>',
    shield: '<path d="m12 3 8 3v5.5c0 4.4-3.4 7.5-8 9.5-4.6-2-8-5.1-8-9.5V6z"/><path d="m8.6 11.8 2.2 2.3 4.6-4.8"/>',
    layers: '<path d="m12 3 9 5-9 5-9-5 9-5zm-9 9 9 5 9-5m-18 4 9 5 9-5"/>',
    plus:'<path d="M12 5v14M5 12h14"/>', sort:'<path d="M4 6h14M4 12h10M4 18h6m8-6v8m-3-3 3 3 3-3"/>',
    key:'<circle cx="8" cy="9" r="4"/><path d="m11 12 8 8 3-3m-7-1 2.5-2.5"/>',
    lock:'<rect x="5" y="10" width="14" height="11" rx="3"/><path d="M8 10V7a4 4 0 0 1 8 0v3m-4 5v2"/>',
    link:'<path d="m10 14 4-4m-6 3-2 2a3.5 3.5 0 0 0 5 5l4-4a3.5 3.5 0 0 0 0-5m1 0 2-2a3.5 3.5 0 0 0-5-5l-4 4a3.5 3.5 0 0 0 0 5"/>',
    chevron:'<path d="m9 6 6 6-6 6"/>', check:'<path d="m4.5 12 5 5 10-11"/>',
    fingerprint:'<path d="M4 12a8 8 0 0 1 16 0v3m-13 4c2-2.4 2-4.6 2-7a3 3 0 0 1 6 0c0 3 .3 5.8 2 7m-11-3c.9-1.5 0-3.7.8-6A5.6 5.6 0 0 1 18 12v3m-6-3c0 3.8-.3 6-2.1 9m3.8-3c0 .8.6 2.1 1 2.6"/>',
    user:'<circle cx="12" cy="8.5" r="3.25"/><path d="M5.8 20v-1a6.2 6.2 0 0 1 12.4 0v1"/>',
    x:'<path d="m6 6 12 12M18 6 6 18"/>', eye:'<path d="M2 12s4-7 10-7 10 7 10 7-4 7-10 7-10-7-10-7z"/><circle cx="12" cy="12" r="3"/>'
  };
  window.icon = (name,size = 20) => '<svg width="'+Number(size)+'" height="'+Number(size)+'" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.65" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">'+(paths[name] || paths.key)+'</svg>';
})();
