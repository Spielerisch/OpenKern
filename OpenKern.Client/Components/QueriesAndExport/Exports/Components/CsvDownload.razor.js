export async function download(source) {
    const response = new Response(await source.stream(), {headers: {"Content-Type": "text/csv;charset=utf-8"}});
    const url = URL.createObjectURL(await response.blob());
    const link = document.createElement("a");
    link.href = url;
    link.download = "view.csv";
    link.click();
    setTimeout(() => URL.revokeObjectURL(url), 30000);
}
