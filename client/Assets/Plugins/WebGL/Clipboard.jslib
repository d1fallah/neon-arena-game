// Browser helpers for the WebGL build: clipboard, share sheet, per-tab storage.
mergeInto(LibraryManager.library, {

  // Returns 1 if the copy was started/succeeded, 0 if no method worked (caller shows a selectable field).
  Neon_CopyToClipboard: function (ptr) {
    var text = UTF8ToString(ptr);
    try {
      if (navigator.clipboard && navigator.clipboard.writeText) {
        navigator.clipboard.writeText(text).catch(function () { legacyCopy(text); });
        return 1;
      }
    } catch (e) { /* fall through to the legacy path */ }
    return legacyCopy(text) ? 1 : 0;

    function legacyCopy(t) {
      try {
        var ta = document.createElement("textarea");
        ta.value = t;
        ta.setAttribute("readonly", "");
        ta.style.position = "fixed";
        ta.style.opacity = "0";
        document.body.appendChild(ta);
        ta.select();
        var ok = document.execCommand("copy");
        document.body.removeChild(ta);
        return ok;
      } catch (e) { return false; }
    }
  },

  // navigator.share (phones). Returns 0 if unsupported.
  Neon_Share: function (titlePtr, textPtr, urlPtr) {
    if (!navigator.share) return 0;
    navigator.share({ title: UTF8ToString(titlePtr), text: UTF8ToString(textPtr), url: UTF8ToString(urlPtr) })
      .catch(function () { /* user cancelled */ });
    return 1;
  },

  Neon_SessionSet: function (keyPtr, valuePtr) {
    try { sessionStorage.setItem(UTF8ToString(keyPtr), UTF8ToString(valuePtr)); } catch (e) { }
  },

  // Returns a malloc'd UTF-8 string (empty if missing). Small, called rarely, so the leak is irrelevant.
  Neon_SessionGet: function (keyPtr) {
    var v = "";
    try { v = sessionStorage.getItem(UTF8ToString(keyPtr)) || ""; } catch (e) { }
    var size = lengthBytesUTF8(v) + 1;
    var buf = _malloc(size);
    stringToUTF8(v, buf, size);
    return buf;
  }
});
