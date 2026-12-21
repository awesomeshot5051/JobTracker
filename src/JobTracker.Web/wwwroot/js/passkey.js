// Passkey ceremonies. Loaded as an external file so the strict Content-Security-Policy (no inline script) holds.
// Buttons carry data-passkey="create" or data-passkey="request" plus the antiforgery header name and token.
// The browser JSON helpers (parse...FromJSON) are required. Older browsers see a disabled button and a message.
(function () {
  "use strict";

  var supported =
    typeof window.PublicKeyCredential !== "undefined" &&
    typeof window.PublicKeyCredential.parseCreationOptionsFromJSON === "function" &&
    typeof window.PublicKeyCredential.parseRequestOptionsFromJSON === "function" &&
    typeof navigator.credentials !== "undefined";

  function setStatus(button, message) {
    var form = button.closest("form");
    var target = form && form.querySelector("[data-passkey-status]");
    if (target) { target.textContent = message; }
  }

  async function run(button) {
    var operation = button.dataset.passkey;
    var form = button.closest("form");
    var field = form && form.querySelector("input[data-passkey-credential]");
    if (!form || !field) { return; }

    button.disabled = true;
    setStatus(button, "");
    try {
      var headers = {};
      headers[button.dataset.csrfHeader] = button.dataset.csrfToken;
      var url = operation === "create" ? "/Account/PasskeyCreationOptions" : "/Account/PasskeyRequestOptions";
      var response = await fetch(url, { method: "POST", credentials: "same-origin", headers: headers });
      if (!response.ok) { throw new Error("The server refused the request (" + response.status + ")."); }
      var options = await response.json();

      var credential;
      if (operation === "create") {
        credential = await navigator.credentials.create({ publicKey: PublicKeyCredential.parseCreationOptionsFromJSON(options) });
      } else {
        credential = await navigator.credentials.get({ publicKey: PublicKeyCredential.parseRequestOptionsFromJSON(options) });
      }

      field.value = JSON.stringify(credential);
      form.submit();
    } catch (error) {
      button.disabled = false;
      var message = error && error.name === "NotAllowedError"
        ? "No passkey was provided. You can try again."
        : (error && error.message) || "The passkey step did not finish.";
      setStatus(button, message);
    }
  }

  document.addEventListener("DOMContentLoaded", function () {
    document.querySelectorAll("[data-passkey]").forEach(function (button) {
      if (!supported) {
        button.disabled = true;
        setStatus(button, "This browser does not support passkeys. Update it, or use another sign-in method.");
        return;
      }

      button.addEventListener("click", function (event) {
        event.preventDefault();
        run(button);
      });
    });
  });
})();
