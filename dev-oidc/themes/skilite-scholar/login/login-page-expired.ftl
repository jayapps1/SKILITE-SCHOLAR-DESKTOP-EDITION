<#import "template.ftl" as layout>
<@layout.skiliteLayout
    title="Sign-in session expired"
    subtitle="For your security, this verification page expired before sign-in finished."
    stepLabel="Session Expired"
    showDevNotice=(realm?? && realm.name?lower_case?contains("dev"))>

  <div class="sk-btn-stack">
    <#if url.loginRestartFlowUrl?has_content>
      <a class="sk-btn sk-btn-primary" href="${url.loginRestartFlowUrl}">Start Sign-In Again</a>
    </#if>
    <#if url.loginAction?has_content>
      <a class="sk-btn sk-btn-secondary" href="${url.loginAction}">Continue Current Session</a>
    </#if>
  </div>
</@layout.skiliteLayout>
