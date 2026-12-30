(function () {
  'use strict';

  var TASKPANE_KEY = 'doc_translator_taskpane_id';

  function getBaseUrl() {
    var href = window.location.href;
    return href.slice(0, href.lastIndexOf('/') + 1);
  }

  function getWpsApp() {
    if (typeof window.wps !== 'undefined') return window.wps;
    if (typeof window.Application !== 'undefined') return window.Application;
    return null;
  }

  function preferredWidth() {
    try {
      var sw = (window.screen && window.screen.availWidth) || 1440;
      return Math.max(460, Math.min(540, Math.round(sw * 0.30)));
    } catch (e) { return 490; }
  }

  function ensureTaskPane(toggle) {
    var app = getWpsApp();
    if (!app) return null;
    var tsId = null;
    try { tsId = app.PluginStorage.getItem(TASKPANE_KEY); } catch (e) { }
    var tp = null;
    if (tsId) {
      try { tp = app.GetTaskPane(tsId); } catch (e) { tp = null; }
    }
    if (!tp) {
      tp = app.CreateTaskPane(getBaseUrl() + 'taskpane.html', '文档翻译');
      var w = preferredWidth();
      try { tp.Width = w; } catch (e) { }
      try { app.PluginStorage.setItem(TASKPANE_KEY, tp.ID); } catch (e) { }
      tp.Visible = true;
      // Set width again after Visible=true so WPS honors initial comfortable width
      try { tp.Width = w; } catch (e) { }
    } else {
      tp.Visible = toggle ? !tp.Visible : true;
    }
    return tp;
  }

  function dispatchAction(actionName) {
    var command = { action: actionName, ts: Date.now() };
    var host = window.WpsTranslateHost;
    if (actionName !== 'abort' && actionName !== 'openSettings' && host && host.activeDocumentId) {
      try { command.documentId = host.activeDocumentId(); }
      catch (e) { window.alert(e.message); return; }
    }
    var payload = JSON.stringify(command);
    try { localStorage.setItem('dt_pending_action', payload); } catch (e) { }
    try {
      var app = getWpsApp();
      if (app && app.PluginStorage) app.PluginStorage.setItem('dt_pending_action', payload);
    } catch (e) { }
    ensureTaskPane(false);
  }

  function runHostCmd(label, method, params) {
    try {
      window.WpsTranslateHost.invoke(method, params || {});
    } catch (e) {
      try { window.alert(label + ' 失败：' + ((e && e.message) || e)); } catch (e2) { }
    }
  }

  window.OnAddinLoad = function (ribbonUI) {
    window._dtRibbonUI = ribbonUI;
    return true;
  };
  window.OnTogglePane = function () { ensureTaskPane(true); };
  window.OnTranslateAll = function () { dispatchAction('translateAll'); };
  window.OnTranslateSelection = function () { dispatchAction('translateSelection'); };
  window.OnAbortTranslate = function () { dispatchAction('abort'); };
  window.OnOpenHelper = function () { dispatchAction('openHelper'); };
  window.OnOpenSettings = function () { dispatchAction('openSettings'); };

  window.OnViewBilingual = function () { runHostCmd('切换双语视图', 'doc.setViewMode', { mode: 'bilingual' }); };
  window.OnViewSource = function () { runHostCmd('切换仅原文视图', 'doc.setViewMode', { mode: 'source' }); };
  window.OnViewTarget = function () { runHostCmd('切换仅译文视图', 'doc.setViewMode', { mode: 'target' }); };
  window.OnExportTarget = function () { runHostCmd('导出纯译文副本', 'doc.exportCopy', { mode: 'target' }); };
  window.OnExportBilingual = function () { runHostCmd('导出双语对照副本', 'doc.exportCopy', { mode: 'bilingual' }); };
  // Confirm inside the task pane, where a running translation can block restoration.
  window.OnRestoreOriginal = function () { dispatchAction('restoreOriginal'); };
})();
