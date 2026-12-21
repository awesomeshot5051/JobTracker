// Shows timestamps in the visitor's own time zone and sends the right UTC offset with the timeline form.
// Loaded as an external file because the Content-Security-Policy forbids inline script.
(function () {
  "use strict";

  // The offset must be the one in force on the date the user typed, not today's: it differs across a
  // daylight saving change. getTimezoneOffset returns minutes to add to local time to get UTC.
  function offsetFor(form) {
    var when = form.querySelector("input[type='datetime-local']");
    var date = when && when.value ? new Date(when.value) : new Date();
    return String(isNaN(date.getTime()) ? new Date().getTimezoneOffset() : date.getTimezoneOffset());
  }

  document.addEventListener("DOMContentLoaded", function () {
    document.querySelectorAll("time[data-local-time]").forEach(function (element) {
      var date = new Date(element.getAttribute("datetime"));
      if (!isNaN(date.getTime())) {
        element.textContent = date.toLocaleString(undefined, { dateStyle: "medium", timeStyle: "short" });
      }
    });

    document.querySelectorAll("input[data-default-now]").forEach(function (input) {
      if (input.value) { return; }
      var now = new Date();
      now.setMinutes(now.getMinutes() - now.getTimezoneOffset());
      input.value = now.toISOString().slice(0, 16);
    });

    document.querySelectorAll("input[data-tz-offset]").forEach(function (input) {
      var form = input.closest("form");
      if (!form) { return; }
      input.value = offsetFor(form);
      form.addEventListener("input", function () { input.value = offsetFor(form); });
      form.addEventListener("submit", function () { input.value = offsetFor(form); });
    });
  });
})();
