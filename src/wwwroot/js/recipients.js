const recipientFiles = document.getElementById('files');
const recipientHeader = new RegExp(recipientFiles.dataset.headerPattern, 'i');
document.getElementById('upload').addEventListener('click', () => recipientFiles.click());

recipientFiles.addEventListener('change', async () => {
  if (!recipientFiles.files.length) return;
  const status = document.getElementById('status');
  const recipients = [];
  const sources = [];
  recipientFiles.disabled = true;
  status.textContent = 'Uploading...';
  try {
    for (const file of recipientFiles.files) {
      const rows = (await file.text()).split(/\r\n?|\n/);
      const start = recipients.length;
      let allowHeader = true;
      for (const [index, line] of rows.entries()) {
        const row = line.trim();
        if (!row) continue;
        if (allowHeader) {
          allowHeader = false;
          if (recipientHeader.test(row.replace(/^"(.*)"$/, '$1').trim())) continue;
        }
        recipients.push(row);
        sources.push({ file: file.name, line: index + 1 });
      }
      if (recipients.length === start) {
        status.textContent = `No email addresses found in ${file.name}. No recipients were changed.`;
        return;
      }
    }

    const resp = await request('/api/recipients', 'POST', { recipients }, { alertOnError: false });
    if (!resp.ok) {
      const source = sources[Number(resp.headers.get('X-Invalid-Recipient-Row')) - 1];
      if (source) {
        status.textContent = `Invalid email address in ${source.file} at line ${source.line}. No recipients were changed.`;
        return;
      }
      const type = resp.headers.get('Content-Type') ?? '';
      const message = type.includes('application/json') ? await resp.json() : type.includes('text/plain') ? await resp.text() : null;
      status.textContent = typeof message === 'string' && message.trim() ? message : `Upload failed (HTTP ${resp.status}).`;
      return;
    }
    const { stored, suppressed } = await resp.json();
    document.getElementById('recipientcount').textContent = stored;
    status.textContent = `Upload complete. ${stored} stored, ${suppressed} suppressed.`;
  } catch {
    status.textContent = 'Upload failed. Check the recipient count before retrying.';
  } finally {
    recipientFiles.disabled = false;
    recipientFiles.value = '';
  }
});
