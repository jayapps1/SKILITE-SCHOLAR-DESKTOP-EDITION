<#import "template.ftl" as layout>
<@layout.skiliteLayout
    title="Sign in with Email"
    subtitle="For existing email-based or administrative accounts."
    stepLabel="Legacy Account Sign-In"
    showDevNotice=(realm.name?lower_case?contains("dev"))>

  <form id="kc-form-login" action="${url.loginAction}" method="post" data-sk-loading="true">
    <div class="sk-field">
      <label class="sk-label" for="username">Email address or username</label>
      <input id="username" name="username" type="text" class="sk-input" value="${login.username!''}" autocomplete="username" autofocus required />
    </div>

    <div class="sk-field">
      <label class="sk-label" for="password">Password</label>
      <input id="password" name="password" type="password" class="sk-input" autocomplete="current-password" required />
    </div>

    <input type="hidden" id="id-hidden-input" name="credentialId" <#if auth.selectedCredential?has_content>value="${auth.selectedCredential}"</#if> />

    <div class="sk-btn-stack">
      <button type="submit" name="login" id="kc-login" class="sk-btn sk-btn-primary" data-loading-text="Signing in…">
        Sign In
      </button>
    </div>
  </form>

  <#if url.loginRestartFlowUrl?has_content>
    <div class="sk-links-row" style="justify-content:center; margin-top:16px">
      <a class="sk-link-btn" href="${url.loginRestartFlowUrl}">Use passwordless phone sign-in instead</a>
    </div>
  </#if>
</@layout.skiliteLayout>
