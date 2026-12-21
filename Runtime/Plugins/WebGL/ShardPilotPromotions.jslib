mergeInto(LibraryManager.library, {
  $ShardPilotPromoRequests: {},
  ShardPilotPromoStart__deps: ['$ShardPilotPromoRequests', 'malloc', 'free'],
  ShardPilotPromoStart: function(address, bearer, tag, timeout, limit, id, callback) {
    var url = UTF8ToString(address), token = UTF8ToString(bearer), validator = UTF8ToString(tag);
    var controller = new AbortController(), jobs = ShardPilotPromoRequests;
    function stop() { finish(0, '', 0, null); }
    jobs[id] = stop;
    var timer = setTimeout(stop, timeout);

    function finish(status, etag, retry, bytes) {
      if (jobs[id] !== stop) return;
      delete jobs[id];
      clearTimeout(timer);
      if (!bytes) controller.abort();

      // Allocate only the delivered bytes. Both views expire when the callback returns.
      var size = bytes ? bytes.length : 0, length = size + etag.length, ptr = 0;
      try {
        if (length) {
          ptr = _malloc(length);
          if (ptr) {
            for (var i = 0; i < etag.length; ++i) HEAPU8[ptr + i] = etag.charCodeAt(i);
            if (size) HEAPU8.set(bytes, ptr + etag.length);
          } else {
            status = 0; etag = ''; retry = 0; size = 0;
          }
        }
        {{{ makeDynCall('viiiiiii', 'callback') }}}(id, status, ptr, etag.length, retry, ptr + etag.length, size);
      } finally {
        if (ptr) _free(ptr);
      }
    }

    Promise.resolve().then(async function() {
      if (jobs[id] !== stop) return;
      var parsed = new URL(url);
      if (parsed.protocol !== 'https:' || parsed.pathname + parsed.search !== url.slice(url.indexOf('/', 8))) throw new Error('target');
      var headers = new Headers();
      if (token) headers.set('Authorization', 'Bearer ' + token);
      if (validator) headers.set('If-None-Match', validator);
      var response = await fetch(url, { headers: headers, credentials: 'omit', redirect: 'error', cache: 'no-store', signal: controller.signal });
      if (jobs[id] !== stop) return;
      var etag = response.headers.get('ETag') || '', retry = response.headers.get('Retry-After') || '';
      if (!/^"g[0-9]+-[a-f0-9]{64}"$/.test(etag) || etag.length > 128) etag = '';
      var seconds = /^[0-9]{1,10}$/.test(retry) && +retry <= 2147483647 ? +retry : 0;
      var buffer = new Uint8Array(limit), size = 0, reader = response.body && response.body.getReader();
      if (reader) for (;;) {
        var chunk = await reader.read();
        if (jobs[id] !== stop) return;
        if (chunk.done) break;
        if (size + chunk.value.length > limit) {
          finish(response.status === 401 || response.status === 404 ? response.status : 0, '', 0, null);
          return;
        }
        buffer.set(chunk.value, size); size += chunk.value.length;
      }
      finish(response.status, etag, seconds, buffer.subarray(0, size));
    }).catch(stop);
  },
  ShardPilotPromoStop__deps: ['$ShardPilotPromoRequests'],
  ShardPilotPromoStop: function(id) {
    var stop = ShardPilotPromoRequests[id];
    if (stop) stop();
  }
});
