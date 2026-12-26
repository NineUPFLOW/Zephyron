import io
import json
import os
import unittest
from unittest.mock import patch
from urllib.parse import parse_qs

import post_release as post


class PostingTests(unittest.TestCase):
    def test_only_stable(self):
        release = dict(tagName="v2.0.6", body="Тест", isDraft=False, isPrerelease=False)
        post.check_release(release)
        for key in ("isDraft", "isPrerelease"):
            with self.assertRaises(SystemExit):
                post.check_release({**release, key: True})
            with self.assertRaises(SystemExit):
                post.check_release({k: v for k, v in release.items() if k != key})

    def test_long_post(self):
        body = "## " + "A" * 5000 + "\n\n**Пример**\n\n"
        text = post.compose(body, "v2.0.6", "")
        self.assertLessEqual(len(text), post.LIMIT)
        self.assertEqual(text.count("<blockquote"), text.count("</blockquote>"))
        self.assertIn("2.0.6", text)
        self.assertIn("ещё", text)

    @patch.dict(os.environ, {"TELEGRAM_CHAT_ID": "local", "TELEGRAM_BOT_TOKEN": "dummy",
                             "TELEGRAM_THREAD_ID": "12"}, clear=True)
    @patch("urllib.request.urlopen")
    def test_topic_and_download(self, transport):
        transport.return_value = io.BytesIO(b'{"ok":true}')
        with patch("sys.stdout", new_callable=io.StringIO):
            post.send("test", "https://example.org/download")
        fields = parse_qs(transport.call_args.args[0].data.decode())
        self.assertEqual(fields["message_thread_id"], ["12"])
        button = json.loads(fields["reply_markup"][0])["inline_keyboard"][0][0]
        self.assertEqual(button["url"], "https://example.org/download")
        transport.return_value = io.BytesIO(b'{"ok":false}')
        with self.assertRaises(SystemExit):
            post.send("test", "https://example.org/download")

    def test_only_requested_release_section_is_used(self):
        body = """## Старое

**Старый пункт.**

## 2.0.6

### Исправлено:

- **Только новый пункт.**

- **Второй новый пункт.**
"""
        text = post.compose(body, "v2.0.6", "")
        self.assertIn("Только новый пункт", text)
        self.assertIn("Второй новый пункт", text)
        self.assertNotIn("Старый пункт", text)

    @patch.dict(os.environ, {"RELEASE_TAG": "v2.0.6", "RELEASE_BODY": "Тест"}, clear=True)
    @patch("sys.argv", ["post_release.py", "--dry-run"])
    @patch("urllib.request.urlopen")
    def test_preview_offline(self, transport):
        with patch("sys.stdout", new_callable=io.StringIO) as stdout:
            post.main()
            self.assertIn("2.0.6", stdout.getvalue())
        transport.assert_not_called()

