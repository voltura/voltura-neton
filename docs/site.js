// The page ships with a usable release link even if GitHub is offline or rate-limits the API.
(async () => {
  const links = [...document.querySelectorAll('a.download')];
  const base = 'https://github.com/voltura/voltura-neton/releases/download/';
  const installer = version => 'Voltura-NetOn-' + version + '-Setup-win-x64.exe';
  const url = version => base + 'v' + version + '/' + installer(version);
  const baked = links[0]?.href.match(/\/download\/v(\d+\.\d+\.\d+)\//)?.[1];
  if (!baked || links.some(link => link.href !== url(baked))) return;

  try {
    const response = await fetch('https://api.github.com/repos/voltura/voltura-neton/releases/latest',
      { headers: { Accept: 'application/vnd.github+json' }, cache: 'no-cache' });
    if (!response.ok) return;
    const release = await response.json();
    if (release.draft !== false || release.prerelease !== false) return;
    const version = /^v((?:0|[1-9]\d{0,4})(?:\.(?:0|[1-9]\d{0,4})){2})$/.exec(release.tag_name)?.[1];
    if (!version) return;
    const current = baked.split('.').map(Number);
    const next = version.split('.').map(Number);
    const change = next.findIndex((part, i) => part !== current[i]);
    if (change < 0 || next[change] < current[change] || next.some(part => part >= 65535)) return;
    if (!release.assets?.some(asset => asset.name === installer(version) && asset.state === 'uploaded'
        && asset.size > 0 && asset.browser_download_url === url(version))) return;
    links.forEach(link => { link.href = url(version); });
  } catch {
    // Keep the working installer linked in the HTML.
  }
})();
