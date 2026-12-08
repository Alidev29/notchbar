// Runs inside the calendar page: when it shows a reminder notification, also hand its title and
// text to calendar.js (which passes them on only if "Next meeting" is on). The notification itself
// is shown as usual.
(() => {
  const post = (title, options) => {
    try {
      window.postMessage({ __notchbar: "notify", title: String(title || "").slice(0, 200),
        body: String((options && options.body) || "").slice(0, 300) }, location.origin);
    } catch (e) { }
  };
  const Original = window.Notification;
  if (Original) {
    const Wrapped = function (title, options) { post(title, options); return new Original(title, options); };
    Wrapped.prototype = Original.prototype;
    Object.defineProperty(Wrapped, "permission", { get: () => Original.permission });
    Wrapped.requestPermission = Original.requestPermission.bind(Original);
    window.Notification = Wrapped;
  }
  if (window.ServiceWorkerRegistration) {
    const show = ServiceWorkerRegistration.prototype.showNotification;
    ServiceWorkerRegistration.prototype.showNotification = function (title, options) { post(title, options); return show.call(this, title, options); };
  }
})();
