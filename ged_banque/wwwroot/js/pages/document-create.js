const radioTous = document.getElementById('visibiliteTous');
const radioGroupes = document.getElementById('visibiliteGroupes');
const blocGroupes = document.getElementById('blocGroupes');
const conteneurGroupes = document.getElementById('conteneurGroupes');
const selecteurGroupe = document.getElementById('selecteurGroupe');

function actualiserAffichageVisibilite() {
    blocGroupes.classList.toggle('d-none', radioTous.checked);
}
radioTous.addEventListener('change', actualiserAffichageVisibilite);
radioGroupes.addEventListener('change', actualiserAffichageVisibilite);
actualiserAffichageVisibilite();

// Ajout d'un groupe
selecteurGroupe.addEventListener('change', function () {
    const option = selecteurGroupe.options[selecteurGroupe.selectedIndex];
    if (!option.value) return;

    const tag = document.createElement('span');
    tag.className = 'badge bg-primary d-inline-flex align-items-center gap-2 py-2 px-2';
    tag.dataset.id = option.value;
    tag.dataset.nom = option.dataset.nom;

    // Built with DOM nodes (never innerHTML): the name of a direction is data, not markup.
    tag.appendChild(document.createTextNode(option.dataset.nom + ' '));
    const retirer = document.createElement('button');
    retirer.type = 'button';
    retirer.className = 'btn-close btn-close-white btn-tag-retirer ged-btn-tag';
    retirer.setAttribute('aria-label', 'Retirer');
    tag.appendChild(retirer);
    const champ = document.createElement('input');
    champ.type = 'hidden';
    champ.name = 'DirectionsAutoriseesIds';
    champ.value = option.value;
    tag.appendChild(champ);

    conteneurGroupes.appendChild(tag);
    option.remove();
    selecteurGroupe.value = '';
});

// Retrait d'un groupe
conteneurGroupes.addEventListener('click', function (e) {
    const bouton = e.target.closest('.btn-tag-retirer');
    if (!bouton) return;

    const tag = bouton.closest('[data-id]');
    const option = document.createElement('option');
    option.value = tag.dataset.id;
    option.dataset.nom = tag.dataset.nom;
    option.textContent = tag.dataset.nom;
    selecteurGroupe.appendChild(option);

    tag.remove();
});

// Recharge la liste des catégories selon le type choisi (page /Documents/Create uniquement)
const selectType = document.getElementById('selectTypeDocument');
const selectCategorie = document.getElementById('selectCategorie');
if (selectType && selectCategorie) {
    const urlCategories = selectCategorie.dataset.urlCategories;
    selectType.addEventListener('change', async function () {
        selectCategorie.innerHTML = '<option value="">-- Sélectionner --</option>';
        if (!this.value) return;
        try {
            const reponse = await fetch(`${urlCategories}?typeDocumentId=${this.value}`);
            if (!reponse.ok) return;
            const categories = await reponse.json();
            for (const c of categories) {
                const option = document.createElement('option');
                option.value = c.id;
                option.textContent = c.nom;
                selectCategorie.appendChild(option);
            }
        } catch { }
    });
}
