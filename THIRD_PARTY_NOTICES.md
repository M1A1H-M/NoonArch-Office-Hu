# Third-party notices

NoonArch Office Hub’s production backend uses only the .NET 8 shared framework. The frontend build uses the following open-source packages:

| Package | Purpose | License |
|---|---|---|
| React | User interface | MIT |
| React DOM | Browser rendering | MIT |
| Vite | Frontend build | MIT |
| `@vitejs/plugin-react` | React/Vite integration | MIT |

Transitive package versions are pinned by `frontend/package-lock.json`; their license files remain in the installed packages. No third-party fonts, photographs, music, trademarks, or proprietary binaries are bundled or fetched by the production UI.

The repository does not copy the entrant’s pre-existing AutoCAD, Contracts, ClickUp, Odoo, or PC-control code. NoonArch Office Hub implements clean connector contracts from the documented local HTTP/API behavior only.
