using FieldDay.Audio;
using UnityEngine;

namespace SpaceFab.Fabrication.Microgames
{
    public class IonPatternData : MonoBehaviour
    {
        public IonFillRenderer[] IonFillRenderers;

        private int m_TotalPoints, m_FilledPoints;

        public bool CompletelyFilled => m_TotalPoints == m_FilledPoints;

        public void SetupRenderers(float density, float fillRadius)
        {
            foreach (var i in IonFillRenderers)
            {
                m_TotalPoints += i.Setup(density, fillRadius);
                i.IsRendering = true;
            }
        }

        public void ProcessWork()
        {
            int filledPoints = 0;
            
            foreach (var i in IonFillRenderers)
            {
                filledPoints += i.ProcessWork();
            }

            if (m_FilledPoints < filledPoints) {
                AudioHandle sfx = Sfx.Play("Fabrication.Ion.Fill");
                Sfx.SetPitch(sfx, 0.5f + (float)filledPoints / m_TotalPoints);
            }

            m_FilledPoints = filledPoints;
        }

        // decouple from process work as this must be called during exit
        public void PerformRendering()
        {
            foreach (var i in IonFillRenderers)
            {
                i.PerformRendering();
            }
        }
    }
}