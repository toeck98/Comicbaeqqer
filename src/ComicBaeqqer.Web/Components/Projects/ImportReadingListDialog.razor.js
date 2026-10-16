// CSV download of the reading list import dialog (module web-dialogs-projects): receives the CSV as DotNetStreamReference
// (Blazor Server streams it to the browser) and hands it to the browser as a file download.
export async function downloadFile(fileName, streamReference) {
    const buffer = await streamReference.arrayBuffer();
    const blob = new Blob([buffer], { type: "text/csv;charset=utf-8" });
    const url = URL.createObjectURL(blob);
    const anchor = document.createElement("a");
    anchor.href = url;
    anchor.download = fileName;
    document.body.appendChild(anchor);
    anchor.click();
    anchor.remove();
    setTimeout(() => URL.revokeObjectURL(url), 10000);
}
