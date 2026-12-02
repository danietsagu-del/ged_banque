document.getElementById('formConfirmerImport')?.addEventListener('submit', function () {
    var b = document.getElementById('btnConfirmerImport');
    if (b) { b.disabled = true; b.textContent = 'Importation…'; }
});
