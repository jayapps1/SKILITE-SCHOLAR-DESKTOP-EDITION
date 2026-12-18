<#import "template.ftl" as layout>
<@layout.skiliteLayout
    title="Set up Cloud Authenticator App"
    subtitle="Scan this QR code with Google Authenticator, Microsoft Authenticator, 2FAS, or any compatible TOTP app."
    stepLabel="Cloud Authenticator Setup"
    showDevNotice=(isDevRealm!false)>

  <div class="sk-alert sk-alert-info">
    This creates a <strong>separate Skilite Cloud authenticator</strong> for online sign-in. Your local desktop authenticator remains strictly offline on your computer and is never uploaded.
  </div>

  <div class="sk-qr-panel">
    <#if qrCodeDataUri?has_content>
      <div class="sk-qr-frame">
        <img src="${qrCodeDataUri}" alt="Skilite Cloud Authenticator QR Code" />
      </div>
    </#if>
    <div style="width:100%">
      <div class="sk-hint" style="margin-bottom:6px">Can't scan the QR code? Enter this manual setup key:</div>
      <div class="sk-manual-key-box">
        <code id="sk-manual-key-text" class="sk-manual-key-code">${manualSetupKey!''}</code>
        <button id="sk-copy-key-btn" type="button" class="sk-copy-btn">Copy key</button>
      </div>
    </div>
  </div>

  <form action="${url.loginAction}" method="post" data-sk-loading="true">
    <input type="hidden" name="skiliteAction" value="submit" />
    <input type="hidden" id="verificationCode" name="verificationCode" value="" />

    <div class="sk-field">
      <label class="sk-label" for="otp-0">Enter the 6-digit code shown in your authenticator app</label>
      <div class="sk-otp-grid" role="group" aria-label="Six digit cloud authenticator confirmation code">
        <input id="otp-0" class="sk-otp-digit" type="text" inputmode="numeric" maxlength="6" autocomplete="one-time-code" aria-label="Digit 1" />
        <input id="otp-1" class="sk-otp-digit" type="text" inputmode="numeric" maxlength="1" aria-label="Digit 2" />
        <input id="otp-2" class="sk-otp-digit" type="text" inputmode="numeric" maxlength="1" aria-label="Digit 3" />
        <input id="otp-3" class="sk-otp-digit" type="text" inputmode="numeric" maxlength="1" aria-label="Digit 4" />
        <input id="otp-4" class="sk-otp-digit" type="text" inputmode="numeric" maxlength="1" aria-label="Digit 5" />
        <input id="otp-5" class="sk-otp-digit" type="text" inputmode="numeric" maxlength="1" aria-label="Digit 6" />
      </div>
    </div>

    <div class="sk-btn-stack">
      <button type="submit" class="sk-btn sk-btn-primary" data-loading-text="Activating Cloud Authenticator…">
        Verify &amp; Activate Cloud Authenticator
      </button>
    </div>
  </form>

  <form action="${url.loginAction}" method="post" style="margin-top:10px">
    <input type="hidden" name="skiliteAction" value="skip_totp_enroll" />
    <button type="submit" class="sk-btn sk-btn-secondary">Skip for now</button>
  </form>
</@layout.skiliteLayout>
