// Logic for /dialer/windows - see index.html. No network requests, nothing stored.
(function () {
  'use strict';
  // Accept ?query (the documented format) and #fragment (never sent to the web server).
  var raw = location.search.length > 1 ? location.search.slice(1) : location.hash.slice(1);
  var params = new URLSearchParams(raw);

  // Remove the credentials from the address bar and from browser history immediately.
  if (history.replaceState) history.replaceState(null, '', location.pathname);

  var accounts = [];
  for (var i = 1; i <= 10; i++) {
    var s = i === 1 ? '' : String(i);
    var user = params.get('user' + s) || params.get('u' + s);
    var pass = params.get('pass' + s) || params.get('p' + s);
    if (!user) continue;
    if (!pass) { accounts = []; break; }
    var domain = params.get('domain' + s) || params.get('domain') || 'sip.ivr.top';
    accounts.push({ name: params.get('name' + s) || user, address: user + '@' + domain });
  }

  if (accounts.length === 0) {
    document.getElementById('error').classList.remove('hidden');
    return;
  }

  var list = document.getElementById('list');
  accounts.forEach(function (a) {
    var row = document.createElement('div');
    row.className = 'acc';
    var dot = document.createElement('span'); dot.className = 'dot';
    var name = document.createElement('strong'); name.textContent = a.name;        // textContent: no HTML injection
    var addr = document.createElement('span'); addr.className = 'ltr'; addr.textContent = a.address;
    row.appendChild(dot); row.appendChild(name); row.appendChild(addr);
    list.appendChild(row);
  });

  // Hand exactly the same parameters to the app; it validates them again and asks the user to confirm.
  var appLink = 'ivrtop-dialer://setup?' + params.toString();
  var open = document.getElementById('open');
  open.href = appLink;
  document.getElementById('ok').classList.remove('hidden');

  // Try once automatically (the browser shows its "open IVRTOP Dialer?" prompt; nothing happens if not installed).
  setTimeout(function () { location.href = appLink; }, 400);
})();
