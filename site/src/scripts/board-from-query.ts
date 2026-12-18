// Runs inline, before the board tabs are parsed (see BoardTabs.astro).
// ?board=esp32c3|esp32s2 stores the choice where Starlight's synced tabs (syncKey "board") read it.
// Plain JavaScript on purpose: the file is inlined as-is. Without JS the first tab (ESP32-C3) shows.
(function () {
  try {
    var labels = { esp32c3: 'ESP32-C3', esp32s2: 'ESP32-S2' };
    var label = labels[new URLSearchParams(location.search).get('board')];
    if (label) localStorage.setItem('starlight-synced-tabs__board', label);
  } catch (e) {}
})();
