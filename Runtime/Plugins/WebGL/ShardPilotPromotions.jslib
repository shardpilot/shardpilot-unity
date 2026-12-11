mergeInto(LibraryManager.library, {
  $ShardPilotPromoRequests: { next: 1, jobs: {} },
  ShardPilotPromoStart__deps: ['$ShardPilotPromoRequests'],
  ShardPilotPromoStart: function(address, bearer, tag, timeout, limit) {
    var url = UTF8ToString(address), token = UTF8ToString(bearer), validator = UTF8ToString(tag);
    var jobs = ShardPilotPromoRequests.jobs, id = ShardPilotPromoRequests.next++;
    var controller = new AbortController(), job = jobs[id] = { controller: controller, bytes: null };
    var headers = new Headers();
    if (token) headers.set('Authorization', 'Bearer ' + token);
    if (validator) headers.set('If-None-Match', validator);
    var timer = setTimeout(function() { controller.abort(); }, timeout);
    function finish(status, etag, retry, bytes) {
      var meta = new TextEncoder().encode(status + '\n' + etag + '\n' + retry + '\n');
      job.bytes = new Uint8Array(meta.length + bytes.length);
      job.bytes.set(meta); job.bytes.set(bytes, meta.length);
    }
    Promise.resolve().then(async function() {
      var parsed = new URL(url);
      if (parsed.protocol !== 'https:' || parsed.pathname + parsed.search !== url.slice(url.indexOf('/', 8))) throw new Error('target');
      var response = await fetch(url, { headers: headers, credentials: 'omit', redirect: 'error', cache: 'no-store', signal: controller.signal });
      var etag = response.headers.get('ETag') || '', retry = response.headers.get('Retry-After') || '';
      if (!/^"g[0-9]+-[a-f0-9]{64}"$/.test(etag) || etag.length > 128) etag = '';
      if (!/^[0-9]{1,10}$/.test(retry)) retry = '';
      var buffer = new Uint8Array(limit), size = 0, reader = response.body && response.body.getReader();
      if (reader) for (;;) {
        var chunk = await reader.read();
        if (chunk.done) break;
        if (size + chunk.value.length > limit) {
          controller.abort();
          finish(response.status === 401 || response.status === 404 ? response.status : 0, '', '', new Uint8Array(0));
          return;
        }
        buffer.set(chunk.value, size); size += chunk.value.length;
      }
      finish(response.status, etag, retry, buffer.subarray(0, size));
    }).catch(function() { finish(0, '', '', new Uint8Array(0)); }).finally(function() { clearTimeout(timer); });
    return id;
  },
  ShardPilotPromoRead__deps: ['$ShardPilotPromoRequests'],
  ShardPilotPromoRead: function(id, buffer, capacity) {
    var job = ShardPilotPromoRequests.jobs[id];
    if (!job || !job.bytes) return 0;
    if (job.bytes.length > capacity) return -1;
    HEAPU8.set(job.bytes, buffer);
    return job.bytes.length;
  },
  ShardPilotPromoStop__deps: ['$ShardPilotPromoRequests'],
  ShardPilotPromoStop: function(id) {
    var jobs = ShardPilotPromoRequests.jobs;
    if (jobs[id]) { jobs[id].controller.abort(); delete jobs[id]; }
  }
});
