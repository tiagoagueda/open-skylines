# CI on source.tiagoagueda.com

The workflow is `.forgejo/workflows/ci.yml`. It runs edit-mode and play-mode
tests on every push and pull request, and builds Linux, Windows and macOS
players on `main` (or when started by hand from the Actions tab).

Until the project has been opened in Unity once and
`ProjectSettings/ProjectVersion.txt` is committed, the workflow only runs its
check job and skips the rest with a warning.

## 1. Register a runner

Unity builds are heavy. Use a machine with about 16 GB RAM, 50 GB free disk and
Docker installed. GameCI's actions start Unity in their own Docker containers,
so the runner must run jobs **on the host**, not inside a job container
(otherwise the nested `docker run` cannot see the checkout).

On that machine, with [forgejo-runner](https://forgejo.org/docs/latest/admin/actions/):

1. In Forgejo, open the repository's **Settings > Actions > Runners** and
   create a registration token.
2. Register with the `unity` label mapped to the host:

   ```
   forgejo-runner register \
     --instance https://source.tiagoagueda.com \
     --token <registration token> \
     --name unity-builder \
     --labels unity:host
   ```

3. Start it (`forgejo-runner daemon`, or as a service). Node.js must be on the
   host's PATH, since the checkout, cache and GameCI actions are JavaScript actions.

## 2. Add the Unity license as secrets

GameCI activates Unity inside the container with your license. In the
repository's **Settings > Actions > Secrets** add:

| Secret | Value |
| --- | --- |
| `UNITY_EMAIL` | Your Unity ID email |
| `UNITY_PASSWORD` | Your Unity ID password |
| `UNITY_LICENSE` | Contents of your `.ulf` license file |

For a Unity Personal license, follow GameCI's
[activation guide](https://game.ci/docs/github/activation) to get the `.ulf`
file. Never commit it; `.gitignore` excludes `*.ulf`.

## 3. Check it

Push any commit, then open the **Actions** tab. The first run takes a while
because it downloads the Unity image and imports the project; later runs reuse
the cached `Library` folder.
