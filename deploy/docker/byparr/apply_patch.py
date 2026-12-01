"""Makes Byparr report the page's real HTTP status in solution.status. Run once at image build, as root.

Stock Byparr always answers status 200, so a missing page would look like a good one to gannet. This records
the status of every main-frame document load and returns the last one: a challenge answers 403 first and the
page that replaces it 200; a missing page 404.

Each edit asserts that its anchor appears exactly once, so a Byparr release that moved the code fails the build
instead of shipping an unpatched image. Touches src/endpoints.py, read_item only.
"""
from pathlib import Path

root = Path("/app/src")


def edit(name: str, old: str, new: str) -> None:
    p = root / name
    s = p.read_text()
    assert s.count(old) == 1, f"patch anchor not found exactly once in {name}: {old!r}"
    p.write_text(s.replace(old, new))


edit("endpoints.py",
     "    await setup_routes(request, dep)\n\n    try:\n        page_request = await _navigate_and_solve(dep, request, timer)\n",
     """    await setup_routes(request, dep)

    document_statuses: list[int] = []

    def record_document_status(response) -> None:
        if response.request.is_navigation_request() and response.frame == dep.page.main_frame:
            document_statuses.append(response.status)

    dep.page.on("response", record_document_status)

    try:
        page_request = await _navigate_and_solve(dep, request, timer)
""")
# The listener goes when the navigation ends, so nothing is left on the page.
edit("endpoints.py",
     '            detail=f"Could not reach the target: {e}",\n        ) from e\n',
     '            detail=f"Could not reach the target: {e}",\n        ) from e\n'
     '    finally:\n        dep.page.remove_listener("response", record_document_status)\n')
edit("endpoints.py",
     "            status=HTTPStatus.OK,\n            cookies=cookies,",
     "            status=document_statuses[-1] if document_statuses else HTTPStatus.OK,\n            cookies=cookies,")
print("gannet status patch applied")
