(function () {
  "use strict";

  // 1. Light / Dark Theme Persistence
  function applyTheme(theme) {
    document.documentElement.setAttribute("data-theme", theme);
    var label = document.getElementById("sk-theme-label");
    if (label) {
      label.textContent = theme === "dark" ? "Light mode" : "Dark mode";
    }
  }

  var savedTheme = null;
  try { savedTheme = localStorage.getItem("skilite_auth_theme"); } catch (_) {}
  if (!savedTheme) {
    savedTheme = window.matchMedia && window.matchMedia("(prefers-color-scheme: dark)").matches
      ? "dark"
      : "light";
  }
  applyTheme(savedTheme);

  document.addEventListener("DOMContentLoaded", function () {
    var toggle = document.getElementById("sk-theme-toggle");
    if (toggle) {
      toggle.addEventListener("click", function () {
        var current = document.documentElement.getAttribute("data-theme") || "light";
        var next = current === "dark" ? "light" : "dark";
        try { localStorage.setItem("skilite_auth_theme", next); } catch (_) {}
        applyTheme(next);
      });
    }

    // 2. 6-Digit Accessible OTP Input Wiring
    var otpInputs = Array.prototype.slice.call(document.querySelectorAll(".sk-otp-digit"));
    var hiddenCode = document.getElementById("verificationCode");
    if (otpInputs.length === 6 && hiddenCode) {
      function syncOtp() {
        hiddenCode.value = otpInputs.map(function (el) { return el.value.replace(/\D/g, ""); }).join("");
      }

      otpInputs.forEach(function (input, idx) {
        input.addEventListener("input", function () {
          var digits = input.value.replace(/\D/g, "");
          if (digits.length > 1) {
            digits.split("").slice(0, 6).forEach(function (d, i) {
              if (otpInputs[i]) otpInputs[i].value = d;
            });
            var focusIdx = Math.min(5, digits.length);
            otpInputs[focusIdx].focus();
          } else {
            input.value = digits;
            if (digits && idx < 5) otpInputs[idx + 1].focus();
          }
          syncOtp();
        });

        input.addEventListener("keydown", function (e) {
          if (e.key === "Backspace" && !input.value && idx > 0) {
            otpInputs[idx - 1].focus();
          } else if (e.key === "ArrowLeft" && idx > 0) {
            otpInputs[idx - 1].focus();
          } else if (e.key === "ArrowRight" && idx < 5) {
            otpInputs[idx + 1].focus();
          }
        });

        input.addEventListener("paste", function (e) {
          var pasted = (e.clipboardData || window.clipboardData).getData("text").replace(/\D/g, "");
          if (pasted.length > 0) {
            e.preventDefault();
            pasted.split("").slice(0, 6).forEach(function (d, i) {
              if (otpInputs[i]) otpInputs[i].value = d;
            });
            syncOtp();
            otpInputs[Math.min(5, pasted.length - 1)].focus();
          }
        });
      });

      if (otpInputs[0]) otpInputs[0].focus();
    }

    // 3. Resend Countdown Timer
    var resendBtn = document.getElementById("sk-resend-btn");
    var countdownSpan = document.getElementById("sk-resend-countdown");
    if (resendBtn && countdownSpan) {
      var remaining = parseInt(resendBtn.getAttribute("data-cooldown") || "0", 10);
      function tick() {
        if (remaining > 0) {
          resendBtn.disabled = true;
          countdownSpan.textContent = "Resend code in " + remaining + "s";
          remaining -= 1;
          window.setTimeout(tick, 1000);
        } else {
          resendBtn.disabled = false;
          countdownSpan.textContent = "Resend verification code";
        }
      }
      tick();
    }

    // 4. Copy Manual Setup Key Button
    var copyBtn = document.getElementById("sk-copy-key-btn");
    var manualCode = document.getElementById("sk-manual-key-text");
    if (copyBtn && manualCode) {
      copyBtn.addEventListener("click", function () {
        var raw = (manualCode.textContent || "").replace(/\s+/g, "");
        if (navigator.clipboard && navigator.clipboard.writeText) {
          navigator.clipboard.writeText(raw).then(function () {
            copyBtn.textContent = "Copied";
            window.setTimeout(function () { copyBtn.textContent = "Copy key"; }, 2000);
          }).catch(function () {});
        }
      });
    }

    // 5. Form Submit Loading State
    var primaryForms = document.querySelectorAll("form[data-sk-loading='true']");
    primaryForms.forEach(function (form) {
      form.addEventListener("submit", function () {
        var btn = form.querySelector("button[type='submit'][data-loading-text]");
        if (btn) {
          btn.disabled = true;
          btn.textContent = btn.getAttribute("data-loading-text");
        }
      });
    });
  });
})();
