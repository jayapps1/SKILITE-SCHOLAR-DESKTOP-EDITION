<#import "template.ftl" as layout>
<@layout.skiliteLayout
    title="Create your Skilite Cloud account"
    subtitle="No username or password needed. Verify your phone number to connect your desktop app."
    stepLabel="Passwordless Registration"
    showDevNotice=(isDevRealm!false)>

  <#if hasPrefilledPhone!false>
    <div class="sk-alert sk-alert-info">
      Reusing your local researcher phone number with your consent. Your local authenticator secret is never shared.
    </div>
  </#if>

  <form action="${url.loginAction}" method="post" data-sk-loading="true">
    <input type="hidden" name="skiliteAction" value="submit" />
    <input type="hidden" name="mode" value="register" />

    <div class="sk-field">
      <label class="sk-label" for="phoneNumber">Phone number</label>
      <div class="sk-phone-row">
        <@layout.countrySelect selected=(countryCode!"+233") />
        <input id="phoneNumber"
               name="phoneNumber"
               type="tel"
               class="sk-input"
               value="${phoneNumber!''}"
               placeholder="054 123 4567"
               autocomplete="tel"
               autofocus
               required />
      </div>
      <div class="sk-hint">We will send a 6-digit verification code to confirm phone ownership.</div>
    </div>

    <label class="sk-checkbox-row" for="acceptTerms">
      <input id="acceptTerms" name="acceptTerms" type="checkbox" value="true" required />
      <span>I accept the Skilite Cloud Account Terms and understand that Starter remains free offline without an online account.</span>
    </label>

    <div class="sk-btn-stack">
      <button type="submit" class="sk-btn sk-btn-primary" data-loading-text="Sending verification code…">
        Send Verification Code
      </button>
    </div>
  </form>

  <div class="sk-links-row">
    <form action="${url.loginAction}" method="post" style="margin:0">
      <input type="hidden" name="skiliteAction" value="switch_signin" />
      <button type="submit" class="sk-link-btn">Already have a Skilite Cloud account? Sign in</button>
    </form>
  </div>
</@layout.skiliteLayout>
